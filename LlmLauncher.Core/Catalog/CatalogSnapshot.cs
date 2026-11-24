using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using LlmLauncher.Data;

namespace LlmLauncher.Core;

public enum CatalogDiagnosticKind { Config, Engine, ModelDirectory, ModelFile, Parameter }

public sealed record CatalogDiagnostic(
    CatalogDiagnosticKind Kind,
    string Message,
    string? Path = null,
    string? Engine = null);

public sealed class CatalogSnapshot
{
    public CatalogSnapshot(
        long generation,
        string engineDir,
        string modelDir,
        string templateDir,
        IReadOnlyList<string> modelFormats,
        IReadOnlyList<Engine> engines,
        IReadOnlyDictionary<string, IReadOnlyList<Model>> modelsByEngine,
        IReadOnlyList<CatalogDiagnostic> diagnostics)
    {
        Generation = generation;
        EngineDir = engineDir;
        ModelDir = modelDir;
        TemplateDir = templateDir;
        Engines = new ReadOnlyCollection<Engine>(engines.ToArray());
        ModelsByEngine = new ReadOnlyDictionary<string, IReadOnlyList<Model>>(
            modelsByEngine.ToDictionary(
                kv => kv.Key,
                kv => (IReadOnlyList<Model>)new ReadOnlyCollection<Model>(kv.Value.ToArray()),
                StringComparer.Ordinal));
        Diagnostics = new ReadOnlyCollection<CatalogDiagnostic>(diagnostics.ToArray());
        ModelFormats = new ReadOnlyCollection<string>(
            modelFormats.Where(x => x.Length > 0)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                        .ToArray());
        CreatedAt = DateTimeOffset.Now;
    }

    public long Generation { get; }
    public string EngineDir { get; }
    public string ModelDir { get; }
    public string TemplateDir { get; }
    public IReadOnlyList<Engine> Engines { get; }
    public IReadOnlyDictionary<string, IReadOnlyList<Model>> ModelsByEngine { get; }
    public IReadOnlyList<CatalogDiagnostic> Diagnostics { get; }
    public IReadOnlyList<string> ModelFormats { get; }
    public DateTimeOffset CreatedAt { get; }

    public IReadOnlyList<Model> ModelsFor(string engineName) =>
        ModelsByEngine.TryGetValue(engineName, out var models)
            ? models
            : Array.Empty<Model>();
}
