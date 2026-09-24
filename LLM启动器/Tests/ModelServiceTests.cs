using System;
using System.IO;
using System.Linq;
using LLM启动器.Core;
using LLM启动器.Data;
using Tests;

public static class ModelServiceTests
{
    public static void Register()
    {
        TestRunner.Case("Model: 递归扫描 + 按引擎格式过滤", () =>
        {
            var dir = MakeTempDir();
            try
            {
                Touch(Path.Combine(dir, "models", "Qwen", "qwen.gguf"));
                Touch(Path.Combine(dir, "models", "bonsai2-27b-ternary.ninfer"));
                Touch(Path.Combine(dir, "models", "notes.txt")); // 非模型扩展名，忽略
                var root = Path.Combine(dir, "models");

                var llama = new ModelService().GetModels(root, Eng("llama_cpp", "gguf"));
                Check.Equal(1, llama.Count, "llama 只列 .gguf");
                Check.Equal(Path.Combine(dir, "models", "Qwen", "qwen.gguf"), llama[0].Path, "路径");
                Check.Equal("Qwen/qwen", llama[0].Display, "显示名=相对根去扩展名");
                Check.Equal("llama_cpp", llama[0].EngineName, "引擎名");

                var ninfer = new ModelService().GetModels(root, Eng("NInfer", "ninfer"));
                Check.Equal(1, ninfer.Count, "NInfer 只列 .ninfer");
                Check.Equal("bonsai2-27b-ternary", ninfer[0].Display, "显示名=去扩展名");
            }
            finally { DeleteDir(dir); }
        });

        TestRunner.Case("Model: mmproj-* 排除（大小写不敏感）", () =>
        {
            var dir = MakeTempDir();
            try
            {
                Touch(Path.Combine(dir, "models", "mmproj-Qwen.gguf"));
                Touch(Path.Combine(dir, "models", "sub", "MMProj-OTHER.gguf"));
                Touch(Path.Combine(dir, "models", "real.gguf"));
                var res = new ModelService().GetModels(Path.Combine(dir, "models"), Eng("llama_cpp", "gguf"));
                Check.Equal(1, res.Count, "只留 real");
                Check.Equal("real", res[0].Display, "留下的是 real");
            }
            finally { DeleteDir(dir); }
        });

        TestRunner.Case("Model: 同名 .txt 存在→ParamPath；不存在→空", () =>
        {
            var dir = MakeTempDir();
            try
            {
                var gguf = Touch(Path.Combine(dir, "a.gguf"));
                Touch(Path.Combine(dir, "a.txt"));      // 换扩展名的同名 txt
                Touch(Path.Combine(dir, "b.gguf"));   // 无 b.txt

                var res = new ModelService().GetModels(dir, Eng("llama_cpp", "gguf"))
                                     .ToDictionary(m => m.Path);
                Check.Equal(Path.ChangeExtension(gguf, ".txt"), res[gguf].ParamPath, "a 带 ParamPath");
                Check.True(res[gguf].HasParamFile, "a HasParamFile=true");
                Check.Equal(string.Empty, res[Path.Combine(dir, "b.gguf")].ParamPath, "b ParamPath 空");
                Check.True(!res[Path.Combine(dir, "b.gguf")].HasParamFile, "b HasParamFile=false");
            }
            finally { DeleteDir(dir); }
        });

        TestRunner.Case("Model: 结果按 Display 排序", () =>
        {
            var dir = MakeTempDir();
            try
            {
                Touch(Path.Combine(dir, "zeta.gguf"));
                Touch(Path.Combine(dir, "alpha.gguf"));
                var res = new ModelService().GetModels(dir, Eng("llama_cpp", "gguf"));
                Check.Seq(new[] { "alpha", "zeta" }, res.Select(m => m.Display), "按显示名排序");
            }
            finally { DeleteDir(dir); }
        });

        TestRunner.Case("Model: 根不存在 / null 引擎 / 空格式 → 空列表", () =>
        {
            Check.Equal(0, new ModelService().GetModels(Path.Combine(MakeTempDir(), "nope"), Eng("llama_cpp", "gguf")).Count, "根不存在");
            Check.Equal(0, new ModelService().GetModels(Directory.GetCurrentDirectory(), null!).Count, "null 引擎");
            var empty = new Engine { Name = "x", ModelFormat = "" };
            Check.Equal(0, new ModelService().GetModels(Directory.GetCurrentDirectory(), empty).Count, "空格式");
        });
    }

    private static Engine Eng(string name, string format) =>
        new() { Name = name, Display = name, ModelFormat = format };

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
