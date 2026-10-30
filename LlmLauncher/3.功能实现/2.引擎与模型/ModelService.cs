using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LlmLauncher.Data;

namespace LlmLauncher.Core;

/// <summary>模型枚举 + 引擎对应。枚举失败不抛异常，但**不再静默** —— 记进 <see cref="Warnings"/>，
/// 与 EngineService / ConfigService 同一套策略（静默返回空会让用户看到「没模型」却不知为什么）。</summary>
public sealed class ModelService
{
    /// <summary>上一次 <see cref="GetModels"/> 的告警（每次调用先清空）。</summary>
    public List<string> Warnings { get; } = new();

    /// <summary>列出某引擎可用的模型：在同一模型根下递归扫描，按引擎格式过滤。</summary>
    public List<Model> GetModels(string modelRoot, Engine engine)
    {
        var res = new List<Model>();
        Warnings.Clear();
        if (engine == null || string.IsNullOrWhiteSpace(engine.ModelFormat)) return res;
        if (string.IsNullOrWhiteSpace(modelRoot) || !Directory.Exists(modelRoot)) return res;

        var pattern = "*." + engine.ModelFormat;   // *.gguf / *.ninfer

        List<string> fileList;
        try
        {
            fileList = Directory.EnumerateFiles(modelRoot, pattern, SearchOption.AllDirectories)
                .ToList();
        }
        catch (Exception ex)
        {
            // 目录枚举失败（IOException/UnauthorizedAccessException）→ 返回空列表，不崩 UI，
            // 但要让用户知道是「扫不动」而不是「真没有」
            Warnings.Add($"扫描模型目录失败（{modelRoot}）：{ex.Message}");
            return res;
        }

        foreach (var f in fileList)
        {
            var baseName = Path.GetFileNameWithoutExtension(f);
            if (string.IsNullOrWhiteSpace(baseName)) continue;

            // 辅助模型（如 gguf 的视觉投影 mmproj-*.gguf）不是可启动模型，排除。
            // 前缀来自引擎配置「辅助模型前缀」（T6：原先这里写死 gguf+mmproj-，新格式接不上）。
            if (engine.AuxModelPrefix.Length > 0 &&
                baseName.StartsWith(engine.AuxModelPrefix, StringComparison.OrdinalIgnoreCase)) continue;

            // 同名 .txt = **换扩展名**（真实文件是 X.gguf 配 X.txt，不是 X.gguf.txt）
            var txt = Path.ChangeExtension(f, ".txt");

            res.Add(new Model
            {
                Display   = ToDisplay(modelRoot, f),
                Path      = f,
                ParamPath = File.Exists(txt) ? txt : string.Empty,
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
