using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Diagnostics;
using LLM启动器.Core;
using LLM启动器.Data;
using Tests;

public static class LauncherServiceTests
{
    public static void Register()
    {
        TestRunner.Case("Launcher: BuildArgs — llama 无txt → -m + 默认参数（§16②）", () =>
        {
            var args = LauncherService.BuildArgs(Llama(), Model(@"C:\m\q.gguf"), null);
            Check.Seq(new[]
            {
                "-m", @"C:\m\q.gguf",
                "--host", "127.0.0.1", "--port", "24548", "-ngl", "99", "-c", "4096", "-t", "8",
            }, args, "与 §16 参考表一致");
        });

        TestRunner.Case("Launcher: BuildArgs — llama 有txt → -m + 仅.txt参数，不叠加默认", () =>
        {
            var param = new Param { SourceFile = "x.txt", Args = new List<string>
                { "--mmproj", @"C:\m\mm.gguf", "-c", "80000" } };
            var args = LauncherService.BuildArgs(Llama(), Model(@"C:\m\q.gguf"), param);
            Check.Seq(new[]
            {
                "-m", @"C:\m\q.gguf", "--mmproj", @"C:\m\mm.gguf", "-c", "80000",
            }, args, "只用 .txt 参数");
            Check.Equal(1, args.Count(a => a == "-m"), "-m 只出现一次");
        });

        TestRunner.Case("Launcher: BuildArgs — NInfer 无txt → 位置参数 + 默认，无--model-id（§16④）", () =>
        {
            var args = LauncherService.BuildArgs(Ninfer(), Model(@"C:\m\b.ninfer"), null);
            Check.Seq(new[]
            {
                @"C:\m\b.ninfer",
                "--host", "127.0.0.1", "--port", "8000", "--numactl", "0",
                "--kv-dtype", "nvfp4", "--max-num-seqs", "8",
            }, args, "与 §16 参考表一致");
            Check.True(!args.Contains("--model-id"), "无 --model-id（引擎读 .ninfer 内置 id）");
        });

        TestRunner.Case("Launcher: BuildArgs — NInfer 有txt → 位置参数 + .txt；显式--model-id保留", () =>
        {
            var param = new Param { SourceFile = "x.txt", Args = new List<string>
                { "--model-id", "custom", "--numactl", "1" } };
            var args = LauncherService.BuildArgs(Ninfer(), Model(@"C:\m\b.ninfer"), param);
            Check.Seq(new[] { @"C:\m\b.ninfer", "--model-id", "custom", "--numactl", "1" }, args,
                "txt 显式写的 --model-id 保留");
        });

        TestRunner.Case("Launcher: Preview — 带空格参数加引号，其余不加", () =>
        {
            var eng = Llama(@"C:\eng\llama-server.exe");
            var model = Model(@"C:\my models\q gguf.gguf");
            var preview = LauncherService.Preview(eng, model, null);
            Check.True(preview.StartsWith(@"C:\eng\llama-server.exe "), "以二进制开头");
            Check.True(preview.Contains("\"C:\\my models\\q gguf.gguf\""), "带空格路径被引号包裹");
        });

        TestRunner.Case("Launcher: Start — 缺exe/缺模型 → 报错不启动；初始 IsRunning=false", () =>
        {
            using var svc = new LauncherService();
            Check.True(!svc.IsRunning, "初始未运行");

            var eng = Llama(Path.Combine(MakeTempDir(), "nope.exe"));
            var modelDir = MakeTempDir();
            var model = Model(Path.Combine(modelDir, "q.gguf"));
            File.WriteAllText(model.Path, "");
            try
            {
                Check.True(!svc.Start(eng, model, null, out var e1), "缺 exe 失败");
                Check.True(e1.Contains("找不到可执行文件"), "报错说明缺 exe");

                eng = Llama(Path.Combine(MakeTempDir(), "llama-server.exe"));
                File.WriteAllText(eng.BinaryPath, "");
                var missing = Path.Combine(MakeTempDir(), "nope.gguf");
                Check.True(!svc.Start(eng, Model(missing), null, out var e2), "缺模型失败");
                Check.True(e2.Contains("模型文件不存在"), "报错说明缺模型");
            }
            finally
            {
                try { Directory.Delete(modelDir, recursive: true); } catch (Exception) { }
            }
        });
        TestRunner.Case("Launcher: 重定向子进程输出按 UTF-8 解码（中文不乱码）", () =>
        {
            var self = Environment.ProcessPath
                       ?? throw new Exception("拿不到当前进程 exe 路径");
            var eng = new Engine { BinaryPath = self, ModelArgFlag = "",
                                   DefaultArgs = new List<string> { "--probe-utf8" } };
            using var svc = new LauncherService();
            var lines = new System.Collections.Generic.List<string>();
            var gate = new object();
            using var exited = new System.Threading.ManualResetEventSlim(false);
            svc.LogLine += l => { Console.Error.WriteLine($"[diag] logline {DateTime.Now:HH:mm:ss.fff}: {l}"); lock (gate) lines.Add(l); };
            svc.Exited   += _ => { Console.Error.WriteLine($"[diag] exited {DateTime.Now:HH:mm:ss.fff}"); exited.Set(); };

            Check.True(svc.Start(eng, Model(self), null, out var err), $"启动应成功: {err}");
            Console.Error.WriteLine($"[diag] Start ok at {DateTime.Now:HH:mm:ss.fff}");
            Check.True(exited.Wait(TimeSpan.FromSeconds(15)), "15 秒内子进程应退出");

            // ReadLine 交付可与 Exited 交错，[cmd]/[done]/[stderr] 行会夹在中间；
            // 不取"最后一行"，而是断言整批日志**存在**预期 UTF-8 行（位置无关，
            // 与真实引擎多行交错日志一致）。给一点时间让可能的尾随 ReadLine 落齐。
            System.Threading.Thread.Sleep(100);
            bool found;
            lock (gate) found = lines.Contains("加载模型: 大模型启动器/模型/models/Qwen3.8-27B 完成 ✓");
            Check.True(found, "UTF-8 日志应含原文中文行（验证子进程输出按 UTF-8 解码）");
        });

        TestRunner.Case("Launcher: 启动竞态 — 已 Dispose 的 _proc 使 IsRunning 不抛（缺陷#5）", () =>
        {
            using var svc = new LauncherService();
            // 用反射把 _proc 指向一个已退出且已 Dispose 的 Process，
            // 模拟子进程极快退出的终态：修复前 IsRunning 会抛 InvalidOperationException。
            var field = typeof(LauncherService).GetField("_proc", BindingFlags.NonPublic | BindingFlags.Instance);
            var fakePsi = new ProcessStartInfo { FileName = "cmd.exe", UseShellExecute = false };
            var p = new Process { StartInfo = fakePsi };
            p.Start();
            p.WaitForExit();
            p.Dispose();
            field.SetValue(svc, p);

            Check.True(!svc.IsRunning, "已 Dispose 的 _proc：IsRunning 应返回 false 且不抛");
            // 再跑一次确认幂等
            Check.True(!svc.IsRunning, "重复调用仍不抛");
        });

        TestRunner.Case("Launcher: Start — 快速退出子进程不遗留孤儿，Exited 后 IsRunning=false（缺陷#5）", () =>
        {
            var self = Environment.ProcessPath
                         ?? throw new Exception("拿不到当前进程 exe 路径");
            var eng = new Engine { BinaryPath = self, ModelArgFlag = "",
                                   DefaultArgs = new List<string> { "--probe-utf8" } };
            using var svc = new LauncherService();
            var exited = new ManualResetEventSlim(false);
            svc.Exited += _ => exited.Set();

            var ok = svc.Start(eng, Model(self), null, out var err);
            Check.True(ok, $"启动应成功: {err}");
            Check.True(exited.Wait(TimeSpan.FromSeconds(15)), "子进程应在 15 秒内退出");
            Thread.Sleep(100);
            // Exited 已触发，_proc 已被 OnExited 置 null；IsRunning 必须返回 false 且不抛
            Check.True(!svc.IsRunning, "子进程退出后 IsRunning 应为 false");
        });
    }

    private static Engine Llama(string? binaryPath = null) => new()
    {
        Name = "llama_cpp",
        BinaryPath = binaryPath ?? @"C:\eng\llama-server.exe",
        ModelArgFlag = "-m",
        DefaultArgs = new List<string>
            { "--host", "127.0.0.1", "--port", "24548", "-ngl", "99", "-c", "4096", "-t", "8" },
    };

    private static Engine Ninfer() => new()
    {
        Name = "NInfer",
        BinaryPath = @"C:\eng\ninfer-serve.exe",
        ModelArgFlag = "",
        DefaultArgs = new List<string>
            { "--host", "127.0.0.1", "--port", "8000", "--numactl", "0", "--kv-dtype", "nvfp4", "--max-num-seqs", "8" },
    };

    private static Model Model(string path) => new() { Path = path };

    private static string MakeTempDir() =>
        Directory.CreateTempSubdirectory("llm_launcher_test_").FullName;
}
