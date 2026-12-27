using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using LlmLauncher.Data;

namespace LlmLauncher.Core;

public sealed record ModelScanResult(
    IReadOnlyDictionary<string, IReadOnlyList<Model>> ModelsByEngine,
    IReadOnlyList<CatalogDiagnostic> Diagnostics);

/// <summary>Scans the model tree once and projects the found artifacts onto every engine format.</summary>
public sealed class ModelService
{
    public ModelScanResult Scan(
        string modelRoot,
        IReadOnlyList<Engine> engines,
        IReadOnlyDictionary<string, ModelParamProfiles>? profiles,
        CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        var diagnostics = new List<CatalogDiagnostic>();
        if (engines.Count == 0)
            return new ModelScanResult(new Dictionary<string, IReadOnlyList<Model>>(), diagnostics);

        var formats = new HashSet<string>(
            engines.Select(x => x.ModelFormat).Where(x => x.Length > 0),
            StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(modelRoot) || !Directory.Exists(modelRoot))
        {
            diagnostics.Add(new CatalogDiagnostic(
                CatalogDiagnosticKind.ModelDirectory, $"模型目录不存在：{modelRoot}", modelRoot));
            return new ModelScanResult(EmptyModels(engines), diagnostics);
        }

        var walk = CatalogDirectoryWalker.Walk(modelRoot, "*", cancel);
        foreach (var issue in walk.Issues)
        {
            var message = issue.Kind switch
            {
                CatalogDirectoryIssueKind.FileEnumeration =>
                    $"扫描模型目录文件失败（{issue.Path}）：{issue.Error}",
                CatalogDirectoryIssueKind.DirectoryEnumeration =>
                    $"枚举模型子目录失败（{issue.Path}）：{issue.Error}",
                CatalogDirectoryIssueKind.AttributeRead =>
                    $"无法读取目录属性（{issue.Path}）：{issue.Error}",
                _ => $"已跳过重解析点目录（避免循环）：{issue.Path}",
            };
            diagnostics.Add(new CatalogDiagnostic(
                CatalogDiagnosticKind.ModelDirectory, message, issue.Path));
        }
        var relevant = walk.Files
            .Where(file =>
            {
                var ext = ExtensionOf(file);
                return formats.Contains(ext);
            })
            .ToList();

        var artifacts = new List<ModelArtifact>();
        foreach (var file in relevant)
        {
            cancel.ThrowIfCancellationRequested();
            var format = ExtensionOf(file);
            if (!formats.Contains(format)) continue;
            var baseName = Path.GetFileNameWithoutExtension(file);
            if (string.IsNullOrWhiteSpace(baseName)) continue;

            long bytes = -1;
            var modified = DateTime.MinValue;
            try
            {
                var info = new FileInfo(file);
                if (info.Exists)
                {
                    bytes = info.Length;
                    modified = info.LastWriteTime;
                }
            }
            catch (Exception ex)
            {
                diagnostics.Add(new CatalogDiagnostic(
                    CatalogDiagnosticKind.ModelFile,
                    $"模型元信息读取失败（{file}）：{ex.Message}", file));
            }

            artifacts.Add(new ModelArtifact(
                file, format, baseName, ToDisplay(modelRoot, file), bytes, modified));
        }

        var byEngine = new Dictionary<string, IReadOnlyList<Model>>(StringComparer.Ordinal);
        foreach (var engine in engines)
        {
            cancel.ThrowIfCancellationRequested();
            var models = new List<Model>();
            var excludedAux = 0;
            foreach (var artifact in artifacts)
            {
                cancel.ThrowIfCancellationRequested();
                if (!artifact.Format.Equals(engine.ModelFormat, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (engine.AuxModelPrefix.Length > 0 &&
                    artifact.BaseName.StartsWith(engine.AuxModelPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    excludedAux++;
                    continue;
                }

                var key = ConfigService.ModelKey(modelRoot, artifact.Path);
                var tiers = profiles is not null && profiles.TryGetValue(key, out var modelProfiles)
                    ? modelProfiles?.Tiers
                    : null;
                var paramPath = !engine.ModelIsConfigFile && tiers is not null && tiers.ContainsKey("默认")
                    ? "config.json:" + key
                    : string.Empty;
                var presets = engine.ModelIsConfigFile || tiers is null
                    ? Array.Empty<ParamTier>()
                    : tiers.Where(t => t.Key.Length > 0 && t.Key != "默认" && t.Value is not null)
                            .OrderBy(t => t.Key, StringComparer.OrdinalIgnoreCase)
                            .Select(t => new ParamTier(t.Key, "config.json:" + key + ":" + t.Key))
                            .ToArray();

                models.Add(new Model
                {
                    Display = artifact.Display,
                    Path = artifact.Path,
                    ParamPath = paramPath,
                    Presets = presets,
                    SizeBytes = artifact.SizeBytes,
                    Modified = artifact.Modified,
                });
            }
            if (models.Count == 0 && excludedAux > 0)
            {
                diagnostics.Add(new CatalogDiagnostic(
                    CatalogDiagnosticKind.ModelDirectory,
                    $"引擎 {engine.Name}：找到 {excludedAux} 个 *.{engine.ModelFormat} 文件，" +
                    $"但都被辅助模型前缀 \"{engine.AuxModelPrefix}\" 排除",
                    modelRoot, engine.Name));
            }
            byEngine[engine.Name] = new ReadOnlyCollection<Model>(
                models.OrderBy(x => x.Display, StringComparer.OrdinalIgnoreCase).ToArray());
        }

        return new ModelScanResult(byEngine, diagnostics);
    }

    private sealed record ModelArtifact(
        string Path,
        string Format,
        string BaseName,
        string Display,
        long SizeBytes,
        DateTime Modified);

    private static Dictionary<string, IReadOnlyList<Model>> EmptyModels(IReadOnlyList<Engine> engines)
    {
        var result = new Dictionary<string, IReadOnlyList<Model>>(StringComparer.Ordinal);
        foreach (var engine in engines)
            result[engine.Name] = Array.Empty<Model>();
        return result;
    }

    private static string ExtensionOf(string path) =>
        Path.GetExtension(path).TrimStart('.').ToLowerInvariant();

    /// <summary>显示名 = 相对模型根、去扩展名的路径（`/` 分隔）。</summary>
    private static string ToDisplay(string modelRoot, string filePath)
    {
        var relDir = Path.GetRelativePath(modelRoot, Path.GetDirectoryName(filePath) ?? string.Empty)
                         .Replace('\\', '/');
        var name = Path.GetFileNameWithoutExtension(filePath);
        return relDir == "." || relDir.Length == 0 ? name : relDir + "/" + name;
    }
}
