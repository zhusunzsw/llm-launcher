using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace LlmLauncher.Core;

/// <summary>从唯一 config.json 导出只读引擎表与参数档示例到 StateRoot/export；
/// 运行时只写状态目录，不回写仓库工作区。仓库内只留规则文档与脱敏默认模板。</summary>
internal static class ConfigExport
{
    public static string DirectoryFor(string stateRoot) => Path.Combine(stateRoot, "export");

    public static void Export(Config config, string exportDir)
    {
        Directory.CreateDirectory(exportDir);
        WriteIfChanged(Path.Combine(exportDir, "engines.md"), BuildEngines(config));
        WriteIfChanged(Path.Combine(exportDir, "param-profiles.md"), BuildParamProfiles(config));
    }

    /// <summary>校验已有导出快照是否与当前唯一 config.json 一致；null = 一致或尚不存在。</summary>
    public static string? Verify(Config config, string exportDir)
    {
        if (!Directory.Exists(exportDir)) return null;
        foreach (var (name, content) in Snapshots(config))
        {
            var path = Path.Combine(exportDir, name);
            if (!File.Exists(path)) return $"导出快照缺失：{path}";
            if (!string.Equals(Text(File.ReadAllText(path)), Text(content), StringComparison.Ordinal))
                return $"导出快照与 config.json 不一致：{path}";
        }
        return null;
    }

    private static IEnumerable<(string Name, string Content)> Snapshots(Config config)
    {
        yield return ("engines.md", BuildEngines(config));
        yield return ("param-profiles.md", BuildParamProfiles(config));
    }

    private static string BuildEngines(Config config)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# 引擎表（导出快照，勿手改）");
        sb.AppendLine();
        sb.AppendLine("来源：唯一 `%LOCALAPPDATA%\\LlmLauncher\\config.json` 的「引擎」节点，由 `LlmLauncher.Core/Config/ConfigExport.cs` 自动生成。");
        sb.AppendLine();
        sb.AppendLine("| 键 | 显示名 | 模型格式 | exe名 | exe路径 | 模型参数 | 模式 | 默认参数 | 辅助模型前缀 | 日志族 | metrics格式 | 流式用量 | 网页对话 | 网页对话路径 | 引擎版本 | 额外模型参数 | 路径参数 |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var kv in config.Engines.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            var e = kv.Value;
            var cells = new[]
            {
                kv.Key, e.Display, e.ModelFormat, e.ExeName, e.ExePath, e.ModelArgFlag, e.ModelParameterMode,
                string.Join(" ", e.DefaultArgs ?? new List<string>()), e.AuxModelPrefix, e.LogFamily,
                e.MetricsMode, e.SupportsStreamUsage?.ToString() ?? "", e.WebUiEnabled?.ToString() ?? "",
                e.WebUiPath, e.VersionTag,
                string.Join(" ", e.ExtraModelFlags ?? new List<string>()),
                string.Join(" ", e.ExtraPathValueFlags ?? new List<string>()),
            };
            sb.AppendLine("| " + string.Join(" | ", cells.Select(Cell)) + " |");
        }
        if (config.Engines.Count == 0) sb.AppendLine();
        return sb.ToString();
    }

    private static string BuildParamProfiles(Config config)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# 参数档示例（导出快照，勿手改）");
        sb.AppendLine();
        sb.AppendLine("来源：唯一 `%LOCALAPPDATA%\\LlmLauncher\\config.json` 的「参数档」节点，由 `LlmLauncher.Core/Config/ConfigExport.cs` 自动生成。");
        sb.AppendLine();
        sb.AppendLine("| 模型（相对模型目录） | 档 | 来源 | 参数（token 行） |");
        sb.AppendLine("|---|---|---|---|");
        var profiles = config.ParamProfiles;
        if (profiles is not null)
        {
            foreach (var model in profiles.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                foreach (var tier in model.Value.Tiers.OrderBy(k => k.Key, StringComparer.Ordinal))
                {
                    var cells = new[]
                    {
                        model.Key, tier.Key, tier.Value.Source,
                        string.Join(" ", tier.Value.Args ?? new List<string>()),
                    };
                    sb.AppendLine("| " + string.Join(" | ", cells.Select(Cell)) + " |");
                }
            }
        }
        return sb.ToString();
    }

    private static string Cell(string value) =>
        string.IsNullOrEmpty(value) ? "" : value.Replace("\r", " ").Replace("\n", " ").Replace("|", "\\|").Trim();

    private static string Text(string value) => value.Replace("\r\n", "\n");

    private static void WriteIfChanged(string path, string content)
    {
        if (File.Exists(path) &&
            string.Equals(Text(File.ReadAllText(path)), Text(content), StringComparison.Ordinal)) return;
        if (File.Exists(path)) File.SetAttributes(path, FileAttributes.Normal);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        File.SetAttributes(path, FileAttributes.ReadOnly);
    }
}
