using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LlmLauncher.Data;

namespace LlmLauncher.Core;

/// <summary>Builds one immutable view of engines, models and preset tiers from a config snapshot.</summary>
public sealed class CatalogService
{
    private readonly EngineService _engines = new();
    private readonly ModelService _models = new();

    public CatalogSnapshot Scan(
        Config config,
        long generation,
        IReadOnlyList<CatalogDiagnostic>? configDiagnostics = null,
        CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        var diagnostics = new List<CatalogDiagnostic>();
        if (configDiagnostics != null) diagnostics.AddRange(configDiagnostics);

        var engineResult = _engines.Scan(config, cancel);
        cancel.ThrowIfCancellationRequested();
        diagnostics.AddRange(engineResult.Diagnostics);
        var modelResult = _models.Scan(config.ModelDir, engineResult.Engines, config.ParamProfiles, cancel);
        diagnostics.AddRange(modelResult.Diagnostics);
        cancel.ThrowIfCancellationRequested();

        var declaredFormats = config.Engines.Values
            .Where(x => x != null)
            .Select(x => x.ModelFormat)
            .ToArray();
        var frozenDiagnostics = diagnostics
            .GroupBy(x => (x.Kind, x.Message, x.Path, x.Engine))
            .Select(x => x.First())
            .OrderBy(x => x.Kind)
            .ThenBy(x => x.Message, StringComparer.Ordinal)
            .ToArray();
        return new CatalogSnapshot(
            generation, config.EngineDir, config.ModelDir, config.TemplateDir, declaredFormats,
            engineResult.Engines,
            modelResult.ModelsByEngine, frozenDiagnostics);
    }

    internal static void RunSelfTest()
    {
        var root = Path.Combine(Path.GetTempPath(), "llm-catalog-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
        }
        catch
        {
            root = Path.Combine(AppContext.BaseDirectory,
                                "llm-catalog-selftest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
        }
        var engineDir = Path.Combine(root, "engines");
        var modelDir = Path.Combine(root, "models");
        try
        {
            Directory.CreateDirectory(engineDir);
            Directory.CreateDirectory(Path.Combine(modelDir, "sub"));
            var exe = Path.Combine(engineDir, "llama-server.exe");
            File.WriteAllText(exe, "selftest");
            File.WriteAllText(Path.Combine(modelDir, "a.gguf"), "0123456789");
            File.WriteAllText(Path.Combine(modelDir, "a.txt"), "--ctx 4096");
            File.WriteAllText(Path.Combine(modelDir, "a.fast.txt"), "--ctx 1024");
            File.WriteAllText(Path.Combine(modelDir, "mmproj-vision.gguf"), "aux");
            File.WriteAllText(Path.Combine(modelDir, "sub", "b.gguf"), "01234");
            File.WriteAllText(Path.Combine(modelDir, "sub", "b.low.txt"), "--ctx 2048");
            File.WriteAllText(Path.Combine(modelDir, "c.strata"), "{}");
            File.WriteAllText(Path.Combine(modelDir, "c.txt"), "--ignored");
            File.WriteAllText(Path.Combine(modelDir, "c.fast.txt"), "--ignored-too");

            var cfg = new Config
            {
                EngineDir = engineDir,
                ModelDir = modelDir,
                ParamProfiles = new Dictionary<string, ModelParamProfiles>
                {
                    ["a.gguf"] = new()
                    {
                        Tiers = new Dictionary<string, ParamProfile>
                        {
                            ["默认"] = new() { Args = new List<string> { "--ctx", "4096" } },
                            ["fast"] = new() { Args = new List<string> { "--ctx", "1024" } },
                        },
                    },
                    ["sub/b.gguf"] = new()
                    {
                        Tiers = new Dictionary<string, ParamProfile>
                        {
                            ["low"] = new() { Args = new List<string> { "--ctx", "2048" } },
                        },
                    },
                },
                Engines = new Dictionary<string, EngineConfig>
                {
                    ["llama"] = new()
                    {
                        Display = "llama",
                        ExePath = exe,
                        ExeName = "llama-server.exe",
                        ModelFormat = "gguf",
                        ModelArgFlag = "-m",
                        AuxModelPrefix = "mmproj-",
                    },
                    ["broken"] = new()
                    {
                        Display = "broken",
                        ExePath = Path.Combine(engineDir, "missing.exe"),
                        ExeName = "missing.exe",
                        ModelFormat = "ninfer",
                    },
                    ["strata"] = new()
                    {
                        Display = "strata",
                        ExePath = exe,
                        ExeName = "llama-server.exe",
                        ModelFormat = "strata",
                        ModelArgFlag = "--config",
                        LogFamily = "strata",
                    },
                    ["template_placeholder"] = new()
                    {
                        Display = "template placeholder",
                        ExePath = string.Empty,
                        ExeName = "llama-server.exe",
                        ModelFormat = "gguf",
                        Placeholder = true,
                    },
                },
            };

            var snapshot = new CatalogService().Scan(cfg, 7, new[]
            {
                new CatalogDiagnostic(CatalogDiagnosticKind.Config, "config warning"),
            });
            Check(snapshot.Generation == 7, "generation preserved");
            Check(snapshot.Diagnostics.Any(x => x.Kind == CatalogDiagnosticKind.Config &&
                                                x.Message == "config warning"), "config diagnostic preserved");
            Check(snapshot.Engines.Count == 2, "engines discovered");
            Check(snapshot.ModelFormats.SequenceEqual(new[] { "gguf", "ninfer", "strata" }),
                  "declared formats preserved");
            Check(snapshot.Diagnostics.Any(x => x.Engine == "broken" &&
                                                x.Message.Contains("显式 exe路径", StringComparison.Ordinal)),
                  "explicit missing binary fails closed");
            Check(snapshot.Engines.All(x => x.Name != "template_placeholder") &&
                  snapshot.Diagnostics.All(x => x.Engine != "template_placeholder"),
                  "template placeholder is not discovered and emits no diagnostic");
            var models = snapshot.ModelsFor("llama");
            Check(models.Count == 2 && models.All(x => !Path.GetFileName(x.Path).StartsWith("mmproj-")),
                  "model format and auxiliary prefix");
            var a = models.Single(x => x.Display == "a");
            Check(a.SizeBytes == 10 && a.Modified != DateTime.MinValue, "model metadata scanned");
            Check(a.HasParamFile && a.Presets.Count == 1 && a.Presets[0].Tag == "fast",
                  "default parameter and preset projected from structured profiles");
            var b = models.Single(x => x.Display == "sub/b");
            Check(!b.HasParamFile && b.Presets.Count == 1 && b.Presets[0].Tag == "low",
                  "nested preset without default projected from structured profiles");
            var configModel = snapshot.ModelsFor("strata").Single(x => x.Display == "c");
            Check(!configModel.HasParamFile && configModel.Presets.Count == 0,
                  "config-file model ignores parameter tiers");

            cfg.ModelDir = Path.Combine(root, "mutated");
            cfg.Engines.Clear();
            Check(snapshot.ModelDir == modelDir && snapshot.Engines.Count == 2 &&
                  snapshot.ModelsFor("llama").Count == 2 && snapshot.ModelFormats.Count == 3,
                  "snapshot detached from mutable config");

            var missing = new Config
            {
                EngineDir = cfg.EngineDir,
                ModelDir = Path.Combine(root, "missing"),
                Engines = new Dictionary<string, EngineConfig>
                {
                    ["llama"] = new()
                    {
                        Display = "llama",
                        ExePath = exe,
                        ExeName = "llama-server.exe",
                        ModelFormat = "gguf",
                    },
                },
            };
            var missingSnapshot = new CatalogService().Scan(missing, 8);
            Check(missingSnapshot.Diagnostics.Any(x => x.Kind == CatalogDiagnosticKind.ModelDirectory),
                  "missing model root diagnosed");

            var invalid = new Config
            {
                EngineDir = engineDir,
                ModelDir = modelDir,
                Engines = new Dictionary<string, EngineConfig>
                {
                    ["invalid"] = new()
                    {
                        Display = "invalid",
                        ExeName = "llama-server.exe",
                        ExePathInvalid = true,
                        ModelFormat = "gguf",
                    },
                },
            };
            var invalidSnapshot = new CatalogService().Scan(invalid, 9);
            Check(invalidSnapshot.Engines.Count == 0 &&
                  invalidSnapshot.Diagnostics.Any(x => x.Engine == "invalid" &&
                                                       x.Message.Contains("格式无效", StringComparison.Ordinal)),
                  "invalid explicit path fails closed");

            using var canceled = new System.Threading.CancellationTokenSource();
            canceled.Cancel();
            var cancelObserved = false;
            try { new CatalogService().Scan(cfg, 9, cancel: canceled.Token); }
            catch (OperationCanceledException) { cancelObserved = true; }
            Check(cancelObserved, "cancellation observed");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("CatalogService selftest failed: " + name);
    }
}
