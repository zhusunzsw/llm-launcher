using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LLM启动器.Data;

namespace LLM启动器.Core;

/// <summary>模型枚举 + 引擎对应。</summary>
public sealed class ModelService
{
    /// <summary>列出某引擎可用的模型：在同一模型根下递归扫描，按引擎格式过滤。</summary>
    public List<Model> GetModels(string modelRoot, Engine engine)
    {
        var res = new List<Model>();
        if (engine == null || string.IsNullOrWhiteSpace(engine.ModelFormat)) return res;
        if (string.IsNullOrWhiteSpace(modelRoot) || !Directory.Exists(modelRoot)) return res;

        var pattern = "*." + engine.ModelFormat;   // *.gguf / *.ninfer

        foreach (var f in Directory.EnumerateFiles(modelRoot, pattern, SearchOption.AllDirectories))
        {
            var baseName = Path.GetFileNameWithoutExtension(f);
            if (string.IsNullOrWhiteSpace(baseName)) continue;

            // 视觉辅助模型 mmproj-*.gguf 不是可启动模型，排除
            if (baseName.StartsWith("mmproj-", StringComparison.OrdinalIgnoreCase)) continue;

            // 同名 .txt = **换扩展名**（真实文件是 X.gguf 配 X.txt，不是 X.gguf.txt）
            var txt = Path.ChangeExtension(f, ".txt");

            res.Add(new Model
            {
                Display    = ToDisplay(modelRoot, f),
                Path       = f,
                Format     = engine.ModelFormat,
                EngineName = engine.Name,
                ParamPath  = File.Exists(txt) ? txt : string.Empty,
            });
        }

        return res.OrderBy(m => m.Display, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>显示名 = 相对模型根、去扩展名的路径（`/` 分隔）。
    /// 用相对路径而不是纯文件名 —— 同名文件分布在不同子目录时才能区分。</summary>
    private static string ToDisplay(string modelRoot, string filePath)
    {
        var relDir = Path.GetRelativePath(modelRoot, Path.GetDirectoryName(filePath) ?? string.Empty)
                         .Replace('\\', '/');
        var name = Path.GetFileNameWithoutExtension(filePath);
        return relDir == "." || relDir.Length == 0 ? name : relDir + "/" + name;
    }
}
