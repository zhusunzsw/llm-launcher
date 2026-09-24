using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LLM启动器.Core;
using Tests;

public static class EngineServiceTests
{
    public static void Register()
    {
        TestRunner.Case("Engine: 两引擎都列（exe 都存在）", () =>
        {
            var dir = MakeTempDir();
            try
            {
                Touch(Path.Combine(dir, "引擎", "llama.cpp", "llama-server.exe"));
                Touch(Path.Combine(dir, "引擎", "ninfer", "ninfer-serve.exe"));
                var cfg = NewCfg(dir, ("llama", "llama-server.exe"), ("ninfer", "ninfer-serve.exe"));
                var res = new EngineService().GetEngines(cfg);
                Check.Equal(2, res.Count, "引擎数");
                Check.Seq(new[] { "llama", "ninfer" }, res.Select(e => e.Name), "引擎顺序（按名排序）");
                Check.True(res.All(e => e.HasBinary), "都应带 exe 路径");
            }
            finally { DeleteDir(dir); }
        });

        TestRunner.Case("Engine: exe 不存在 → 不列 + Warnings 有原因", () =>
        {
            var dir = MakeTempDir();
            try
            {
                Touch(Path.Combine(dir, "引擎", "llama.cpp", "llama-server.exe"));
                var cfg = NewCfg(dir, ("llama", "llama-server.exe"), ("ghost", "ghost-serve.exe"));
                var svc = new EngineService();
                var res = svc.GetEngines(cfg);
                Check.Equal(1, res.Count, "只列 llama");
                Check.Equal("llama", res[0].Name, "列出的是 llama");
                Check.True(svc.Warnings.Any(w => w.Contains("ghost-serve.exe")), "Warnings 应说明缺失 exe");
            }
            finally { DeleteDir(dir); }
        });

        TestRunner.Case("Engine: 同名 exe 多个 → 取字典序第一个 + ambiguous", () =>
        {
            var dir = MakeTempDir();
            try
            {
                // 复现 §5.1 的真实场景：build/apps 与 build-vision/apps 各一个 ninfer-serve.exe
                var p1 = Touch(Path.Combine(dir, "引擎", "ninfer", "build", "apps", "ninfer-serve.exe"));
                var p2 = Touch(Path.Combine(dir, "引擎", "ninfer", "build-vision", "apps", "ninfer-serve.exe"));
                var cfg = NewCfg(dir, ("ninfer", "ninfer-serve.exe"));
                var svc = new EngineService();
                var res = svc.GetEngines(cfg);
                Check.Equal(1, res.Count, "引擎数");
                Check.True(res[0].BinaryAmbiguous, "ambiguous 应置位");
                // '-'(0x2D) < '\\'(0x5C)，字典序第一个是 build-vision 那个
                Check.Equal(new[] { p1, p2 }.OrderBy(p => p, StringComparer.Ordinal).First(), res[0].BinaryPath, "取字典序第一个");
                Check.True(svc.Warnings.Any(w => w.Contains("2 个")), "Warnings 应报多个命中");
            }
            finally { DeleteDir(dir); }
        });

        TestRunner.Case("Engine: exe路径 优先于搜索", () =>
        {
            var dir = MakeTempDir();
            try
            {
                var explicitExe = Touch(Path.Combine(dir, "别处", "llama-server.exe"));
                Touch(Path.Combine(dir, "引擎", "llama.cpp", "llama-server.exe")); // 搜索目录里也有
                var cfg = NewCfg(dir, ("llama", "llama-server.exe"));
                cfg.Engines["llama"].ExePath = explicitExe;
                var res = new EngineService().GetEngines(cfg);
                Check.Equal(1, res.Count, "引擎数");
                Check.Equal(explicitExe, res[0].BinaryPath, "应取 exe路径 指定值");
            }
            finally { DeleteDir(dir); }
        });
    }

    private static Config NewCfg(string dir, params (string Name, string ExeName)[] engines)
    {
        var dict = new Dictionary<string, EngineConfig>();
        foreach (var (name, exe) in engines)
            dict[name] = new EngineConfig { Display = name, ModelFormat = "gguf", ExeName = exe };
        return new Config { EngineDir = Path.Combine(dir, "引擎"), Engines = dict };
    }

    private static string Touch(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        return path;
    }

    private static string MakeTempDir() =>
        Directory.CreateTempSubdirectory("llm_launcher_test_").FullName;

    private static void DeleteDir(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch (Exception) { }
    }
}
