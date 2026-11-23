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

        var relevant = EnumerateRelevantFiles(modelRoot, formats, diagnostics, cancel);
        var txtByDirectory = relevant
            .Where(x => ExtensionOf(x).Equals("txt", StringComparison.OrdinalIgnoreCase))
            .GroupBy(x => Path.GetDirectoryName(x) ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => g.GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                      .ToDictionary(x => x.Key!, x => x.First(), StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase);

        var artifacts = new List<ModelArtifact>();
        foreach (var file in relevant)
        {
            cancel.ThrowIfCancellationRequested();
            var format = ExtensionOf(file);
            if (!formats.Contains(format)) continue;
            var baseName = Path.GetFileNameWithoutExtension(file);
            if (string.IsNullOrWhiteSpace(baseName)) continue;

            var dir = Path.GetDirectoryName(file) ?? string.Empty;
            var siblingTxt = txtByDirectory.TryGetValue(dir, out var files)
                ? files
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var paramPath = siblingTxt.TryGetValue(baseName + ".txt", out var defaultTxt)
                ? defaultTxt : string.Empty;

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
                file, format, baseName, ToDisplay(modelRoot, file), paramPath,
                FindPresets(baseName, siblingTxt), bytes, modified));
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

                models.Add(new Model
                {
                    Display = artifact.Display,
                    Path = artifact.Path,
                    ParamPath = engine.ModelIsConfigFile ? string.Empty : artifact.ParamPath,
                    Presets = engine.ModelIsConfigFile ? Array.Empty<ParamTier>() : artifact.Presets,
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
        string ParamPath,
        IReadOnlyList<ParamTier> Presets,
        long SizeBytes,
        DateTime Modified);

    private static IReadOnlyList<ParamTier> FindPresets(
        string baseName, IReadOnlyDictionary<string, string> siblingTxt)
    {
        var prefix = baseName + ".";
        var tiers = new List<ParamTier>();
        foreach (var kv in siblingTxt)
        {
            if (!kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                !kv.Key.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                continue;
            var tagLength = kv.Key.Length - prefix.Length - 4;
            if (tagLength <= 0) continue;
            var tag = kv.Key.Substring(prefix.Length, tagLength);
            tiers.Add(new ParamTier(tag, kv.Value));
        }
        return new ReadOnlyCollection<ParamTier>(
            tiers.OrderBy(x => x.Tag, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static Dictionary<string, IReadOnlyList<Model>> EmptyModels(IReadOnlyList<Engine> engines)
    {
        var result = new Dictionary<string, IReadOnlyList<Model>>(StringComparer.Ordinal);
        foreach (var engine in engines)
            result[engine.Name] = Array.Empty<Model>();
        return result;
    }

    private static List<string> EnumerateRelevantFiles(
        string root, HashSet<string> formats, List<CatalogDiagnostic> diagnostics,
        CancellationToken cancel)
    {
        var files = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);

        while (pending.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            var dir = pending.Pop();
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly))
                {
                    cancel.ThrowIfCancellationRequested();
                    var ext = ExtensionOf(file);
                    if (ext.Equals("txt", StringComparison.OrdinalIgnoreCase) ||
                        formats.Contains(ext))
                        files.Add(file);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                diagnostics.Add(new CatalogDiagnostic(
                    CatalogDiagnosticKind.ModelDirectory,
                    $"扫描模型目录文件失败（{dir}）：{ex.Message}", dir));
            }

            try
            {
                foreach (var child in Directory.EnumerateDirectories(dir, "*", SearchOption.TopDirectoryOnly))
                {
                    cancel.ThrowIfCancellationRequested();
                    FileAttributes attributes;
                    try { attributes = File.GetAttributes(child); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        diagnostics.Add(new CatalogDiagnostic(
                            CatalogDiagnosticKind.ModelDirectory,
                            $"无法读取目录属性（{child}）：{ex.Message}", child));
                        continue;
                    }

                    if ((attributes & FileAttributes.ReparsePoint) == 0)
                        pending.Push(child);
                    else
                        diagnostics.Add(new CatalogDiagnostic(
                            CatalogDiagnosticKind.ModelDirectory,
                            $"已跳过重解析点目录（避免循环）：{child}", child));
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                diagnostics.Add(new CatalogDiagnostic(
                    CatalogDiagnosticKind.ModelDirectory,
                    $"枚举模型子目录失败（{dir}）：{ex.Message}", dir));
            }
        }
        return files;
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
