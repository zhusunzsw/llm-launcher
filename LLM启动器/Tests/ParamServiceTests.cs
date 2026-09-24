using System;
using System.IO;
using System.Linq;
using LLM启动器.Core;
using LLM启动器.Data;
using Tests;

public static class ParamServiceTests
{
    public static void Register()
    {
        TestRunner.Case("Param: 引号感知分词（含空格一个 token；未闭合取到行尾）", () =>
        {
            var toks = ParamService.Tokenize("--mmproj \"C:\\x\\mmproj y.gguf\" -ncg 99");
            Check.Seq(new[] { "--mmproj", "C:\\x\\mmproj y.gguf", "-ncg", "99" }, toks, "分词结果");

            var unclosed = ParamService.Tokenize("-p \"abc def");
            Check.Seq(new[] { "-p", "abc def" }, unclosed, "未闭合引号取到行尾");
        });

        TestRunner.Case("Param: 完整管线 — 去exe名 + 去-m + 留--mmproj + 路径重写", () =>
        {
            var dir = MakeTempDir();
            try
            {
                // 真实模型根里的文件（重写目标）
                var mm = Touch(Path.Combine(dir, "models", "Qwen", "mmproj-Qwen.gguf"));
                // 旧 txt：第一行完整命令行，含注释行与空行
                var txt = Path.Combine(dir, "a.txt");
                File.WriteAllLines(txt, new[]
                {
                    "llama-server.exe -m \"C:\\llama.cpp\\models\\Qwen\\q.gguf\" --mmproj \"C:\\llama.cpp\\models\\Qwen\\mmproj-Qwen.gguf\" -ncg 99",
                    "",
                    "#--no-mmproj-offload",
                });

                var root = Path.Combine(dir, "models");
                var eng = new Engine { Name = "llama_cpp", BinaryName = "llama-server", ModelArgFlag = "-m" };
                var p = new ParamService().Read(txt, root, root, eng);

                Check.True(p.HasFile, "HasFile");
                Check.Seq(
                    new[] { "--mmproj", Path.GetFullPath(mm), "-ncg", "99" },
                    p.Args,
                    "exe名与 -m 值被剔除；--mmproj 连值保留并重写");
                Check.True(p.Rewritten.Any(w => w.Contains("mmproj-Qwen.gguf")), "Rewritten 有记录");
            }
            finally { DeleteDir(dir); }
        });

        TestRunner.Case("Param: 注释只认行首；空行跳过", () =>
        {
            var dir = MakeTempDir();
            try
            {
                var txt = Path.Combine(dir, "b.txt");
                File.WriteAllLines(txt, new[] { "# comment", "", "-c 4096" });
                var p = new ParamService().Read(txt, dir, dir, null!);
                Check.Seq(new[] { "-c", "4096" }, p.Args, "注释与空行跳过");
            }
            finally { DeleteDir(dir); }
        });

        TestRunner.Case("Param: 模型参数剔除 — -m值 / --model=x / 裸.ninfer位置参数", () =>
        {
            var dir = MakeTempDir();
            try
            {
                var txt = Path.Combine(dir, "c.txt");
                File.WriteAllLines(txt, new[]
                {
                    "ninfer-serve.exe C:\\old\\bonsai.ninfer -m \"C:\\old\\a.gguf\" --model=C:\\old\\b.gguf -ncg 99 --kv-dtype nvfp4",
                });
                var eng = new Engine { Name = "NInfer", BinaryName = "ninfer-serve", ModelArgFlag = "" };
                var p = new ParamService().Read(txt, dir, dir, eng);
                Check.Seq(new[] { "-ncg", "99", "--kv-dtype", "nvfp4" }, p.Args,
                    "旧 -m 值、--model=x、裸 .ninfer 全部剔除；其余保留");
            }
            finally { DeleteDir(dir); }
        });

        TestRunner.Case("Param: 尾匹配重写 — 最长尾优先；模板根也参与", () =>
        {
            var dir = MakeTempDir();
            try
            {
                var m = Touch(Path.Combine(dir, "models", "deep", "f.gguf"));
                var t = Touch(Path.Combine(dir, "templates", "tpl.txt"));
                // 旧路径盘符不同、尾段命中 models 根
                Check.Equal(Path.GetFullPath(m),
                    ParamService.ResolveByTail(@"C:\llama.cpp\models\deep\f.gguf", Path.Combine(dir, "models")),
                    "模型根按尾命中");
                // 模板文件在另一个根
                Check.Equal(Path.GetFullPath(t),
                    ParamService.ResolveByTail(@"C:\llama.cpp\templates\tpl.txt", Path.Combine(dir, "templates")),
                    "模板根命中");
                // 两个根都试：模型根在前，先到先得
                Check.Equal(null,
                    ParamService.ResolveByTail(@"C:\nowhere\x.gguf", dir),
                    "无命中返回 null");
            }
            finally { DeleteDir(dir); }
        });

        TestRunner.Case("Param: 尾匹配失败且路径不存在 → 原样保留 + Warnings", () =>
        {
            var dir = MakeTempDir();
            try
            {
                var txt = Path.Combine(dir, "d.txt");
                File.WriteAllLines(txt, new[] { "--grammar-file C:\\nowhere\\g.gbnf" });
                var p = new ParamService().Read(txt, dir, dir, null!);
                Check.Seq(new[] { "--grammar-file", "C:\\nowhere\\g.gbnf" }, p.Args, "原样保留");
                Check.True(p.Warnings.Any(w => w.Contains("g.gbnf")), "Warnings 有记录");
            }
            finally { DeleteDir(dir); }
        });

        TestRunner.Case("Param: paramPath 为空/不存在 → HasFile=false", () =>
        {
            var p1 = new ParamService().Read(string.Empty, "", "", null!);
            Check.True(!p1.HasFile, "空路径");
            var p2 = new ParamService().Read(Path.Combine(MakeTempDir(), "nope.txt"), "", "", null!);
            Check.True(!p2.HasFile, "不存在");
        });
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
