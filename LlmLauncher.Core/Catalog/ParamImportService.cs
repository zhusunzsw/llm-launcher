using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LlmLauncher.Data;

namespace LlmLauncher.Core;

public sealed record ParamImportResult(
    bool Changed,
    int Models,
    int Tiers,
    IReadOnlyList<CatalogDiagnostic> Diagnostics);

/// <summary>首启一次性把模型目录的同名 X.txt / X.档名.txt 规范化导入 config.json 的「参数档」；
/// 原 .txt 保持只读不动，不再作为运行时来源。</summary>
public sealed class ParamImportService
{
    private readonly ConfigService _config;
    private readonly ParamService _paramService = new();

    public ParamImportService(ConfigService config) => _config = config;

    /// <summary>仅当 config.json 尚无「参数档」节点时首启导入一次；已导入则不做任何写操作。</summary>
    public ParamImportResult? EnsureImported(Config config, CatalogSnapshot catalog)
        => config.ParamProfiles is null ? Import(config, catalog) : null;

    /// <summary>「重新导入 .txt」入口：覆盖旧文件手工修改后的结构化档，仍不动 .txt 本身。</summary>
    public ParamImportResult Import(Config config, CatalogSnapshot catalog)
    {
        var diagnostics = new List<CatalogDiagnostic>();
        var profiles = new Dictionary<string, ModelParamProfiles>(StringComparer.Ordinal);
        // 目录尚未挂载/引擎未配置时不要写入空「参数档」：否则 ParamProfiles 非 null，后续扫描永久跳过自动导入。
        var hasScannableModel = catalog.Engines.Any(e => !e.ModelIsConfigFile && catalog.ModelsFor(e.Name).Count > 0);
        if (!hasScannableModel)
            return new ParamImportResult(false, 0, 0, diagnostics);
        var modelRoot = catalog.ModelDir.Length > 0 ? catalog.ModelDir : config.ModelDir;
        var models = 0;
        var tiers = 0;
        // 参数档按模型全局存储；同格式多引擎共享模型时只由首个引擎导入，后续引擎不覆盖已导入档位。
        var seen = new Dictionary<string, (string Engine, string Signature)>(StringComparer.Ordinal);

        foreach (var engine in catalog.Engines)
        {
            if (engine.ModelIsConfigFile) continue;
            foreach (var model in catalog.ModelsFor(engine.Name))
            {
                var key = ConfigService.ModelKey(modelRoot, model.Path);
                var signature = EngineNormalizationSignature(config, engine);
                if (seen.TryGetValue(key, out var previous))
                {
                    if (!string.Equals(previous.Signature, signature, StringComparison.Ordinal))
                    {
                        diagnostics.Add(new CatalogDiagnostic(CatalogDiagnosticKind.Parameter,
                            $"模型「{model.Display}」被同格式多引擎共享，但引擎 {previous.Engine} 与 {engine.Name} 的「模型参数/额外模型参数/路径参数」口径不同；参数档保持按模型全局，未用 {engine.Name} 覆盖已导入档位，请核对各引擎的启动参数。",
                            model.Path, engine.Name));
                    }
                    continue;
                }
                var modelTiers = new Dictionary<string, ParamProfile>(StringComparer.Ordinal);
                foreach (var (rawTag, txtPath) in FindTxtTiers(model.Path))
                {
                    var tag = rawTag.Length == 0 ? "默认" : rawTag;
                    var read = _paramService.Read(txtPath, modelRoot, config.TemplateDir,
                                                 engine, catalog.ModelFormats);
                    diagnostics.AddRange(read.Diagnostics);
                    if (!read.Param.HasFile) continue;
                    modelTiers[tag] = new ParamProfile
                    {
                        Args = read.Param.Args,
                        Source = SafeRelative(modelRoot, txtPath),
                    };
                }
                if (modelTiers.Count == 0) continue;
                seen[key] = (engine.Name, signature);
                profiles[key] = new ModelParamProfiles { Tiers = modelTiers };
                models++;
                tiers += modelTiers.Count;
            }
        }

        if (!_config.SaveParamProfiles(profiles, out var error))
        {
            diagnostics.Add(new CatalogDiagnostic(CatalogDiagnosticKind.Config,
                $"config.json 的参数档写入失败（原 .txt 未改动）：{error}", _config.ConfigPath));
            return new ParamImportResult(false, 0, 0, diagnostics);
        }
        return new ParamImportResult(true, models, tiers, diagnostics);
    }

    private static string EngineNormalizationSignature(Config config, Engine engine)
    {
        config.Engines.TryGetValue(engine.Name, out var ec);
        var modelArg = (ec?.ModelArgFlag ?? engine.Capabilities.ModelArgFlag ?? string.Empty).Trim().ToLowerInvariant();
        return modelArg + "|" + string.Join(",", NormalizeFlagList(ec?.ExtraModelFlags)) + "|" +
               string.Join(",", NormalizeFlagList(ec?.ExtraPathValueFlags));
    }

    private static string[] NormalizeFlagList(IEnumerable<string>? values) =>
        (values ?? Array.Empty<string>())
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(v => v, StringComparer.Ordinal)
            .ToArray();

    private static IEnumerable<(string Tag, string Path)> FindTxtTiers(string modelPath)
    {
        var defaultTxt = Path.ChangeExtension(modelPath, ".txt");
        if (File.Exists(defaultTxt)) yield return (string.Empty, defaultTxt);

        var dir = Path.GetDirectoryName(modelPath);
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) yield break;
        var baseName = Path.GetFileNameWithoutExtension(modelPath);
        var prefix = baseName + ".";
        string[] files;
        try { files = Directory.GetFiles(dir, prefix + "*.txt"); }
        catch { yield break; }
        foreach (var file in files.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(file);
            if (!name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) continue;
            var tag = name.Substring(prefix.Length, name.Length - prefix.Length - 4);
            if (tag.Length > 0) yield return (tag, file);
        }
    }

    private static string SafeRelative(string root, string path)
    {
        try { return Path.GetRelativePath(root, path).Replace('\\', '/'); }
        catch { return path.Replace('\\', '/'); }
    }

    internal static void RunSelfTest()
    {
        var root = Path.Combine(Path.GetTempPath(), "llm-import-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            var modelDir = Path.Combine(root, "models");
            Directory.CreateDirectory(modelDir);
            var model = Path.Combine(modelDir, "a.gguf");
            var txt = Path.Combine(modelDir, "a.txt");
            var fast = Path.Combine(modelDir, "a.fast.txt");
            File.WriteAllText(model, "model");
            File.WriteAllText(Path.Combine(root, "llama-server.exe"), "exe");
            File.WriteAllText(txt, "llama-server.exe -m old.gguf --ctx 4096 --port 8090");
            File.WriteAllText(fast, "--ctx 1024");
            var beforeTxt = File.ReadAllText(txt);

            var cfg = new ConfigService(root, root);
            var emptyProfiles = new Config
            {
                EngineDir = root,
                ModelDir = modelDir,
                TemplateDir = root,
                Engines = new Dictionary<string, EngineConfig>
                {
                    ["llama"] = new()
                    {
                        Display = "llama",
                        ExePath = Path.Combine(root, "llama-server.exe"),
                        ExeName = "llama-server.exe",
                        ModelFormat = "gguf",
                        ModelArgFlag = "-m",
                    },
                },
            };
            var catalog = new CatalogService().Scan(emptyProfiles, 1);
            var engine = catalog.Engines.Single();
            var import = new ParamImportService(cfg);
            var first = import.EnsureImported(emptyProfiles, catalog);
            Check(first is { Changed: true, Models: 1, Tiers: 2 },
                  "first launch imports default and named tiers");
            Check(import.EnsureImported(cfg.Current, catalog) is null, "import runs once");
            Check(File.ReadAllText(txt) == beforeTxt, "source txt untouched");

            var freshConfig = new Config
            {
                EngineDir = root,
                ModelDir = modelDir,
                TemplateDir = root,
                Engines = emptyProfiles.Engines,
                ParamProfiles = cfg.Current.ParamProfiles,
            };
            var fresh = new CatalogService().Scan(freshConfig, 2);
            var scanned = fresh.ModelsFor("llama").Single();
            Check(scanned.HasParamFile && scanned.Presets.Count == 1 && scanned.Presets[0].Tag == "fast",
                  "tiers come from config.json");

            var read = ParamSelectionReader.Read(new ParamService(), cfg, engine, scanned, "",
                modelDir, root, fresh.ModelFormats, "默认");
            Check(read.Param?.HasFile == true && read.Param.Args.Contains("--ctx") &&
                  !read.Param.Args.Contains("old.gguf") && read.Param.Args.Contains("--port") &&
                  read.Param.Args.Contains("8090"), "imported profile normalized and drives launch plan");

            File.WriteAllText(txt, "--ctx 8192");
            var afterEdit = ParamSelectionReader.Read(new ParamService(), cfg, engine, scanned, "",
                modelDir, root, fresh.ModelFormats, "默认");
            Check(afterEdit.Param?.Args.Contains("8192") != true, "txt is no longer runtime source");

            var reimport = import.Import(freshConfig, catalog);
            Check(reimport.Changed && reimport.Tiers == 2, "reimport entry overwrites profiles");
            var afterReimport = ParamSelectionReader.Read(new ParamService(), cfg, engine, scanned, "",
                modelDir, root, fresh.ModelFormats, "默认");
            Check(afterReimport.Param?.Args.Contains("8192") == true, "reimport picks up edited txt");

            // 同格式 CUDA/CPU 两套 gguf 引擎共享同一模型：冲突诊断可见，且各自启动命令按当前引擎规范化。
            var sharedRoot = Path.Combine(root, "shared");
            Directory.CreateDirectory(sharedRoot);
            var sharedModelDir = Path.Combine(sharedRoot, "models");
            Directory.CreateDirectory(sharedModelDir);
            var sharedModel = Path.Combine(sharedModelDir, "m.gguf");
            var sharedExe = Path.Combine(sharedRoot, "llama-server.exe");
            File.WriteAllText(sharedModel, "model");
            File.WriteAllText(sharedExe, "exe");
            File.WriteAllText(Path.Combine(sharedModelDir, "m.txt"),
                "llama-server.exe -m old.gguf --ctx 4096 --port 8090");
            var sharedConfig = new Config
            {
                EngineDir = sharedRoot,
                ModelDir = sharedModelDir,
                TemplateDir = sharedRoot,
                Engines = new Dictionary<string, EngineConfig>
                {
                    ["llama_cpu"] = new()
                    {
                        Display = "CPU gguf", ExePath = sharedExe, ExeName = "llama-server.exe",
                        ModelFormat = "gguf", ModelArgFlag = "",
                    },
                    ["llama_cuda"] = new()
                    {
                        Display = "CUDA gguf", ExePath = sharedExe, ExeName = "llama-server.exe",
                        ModelFormat = "gguf", ModelArgFlag = "-m",
                    },
                },
            };
            var sharedCatalog = new CatalogService().Scan(sharedConfig, 3);
            var sharedCfg = new ConfigService(sharedRoot, sharedRoot);
            var sharedImport = new ParamImportService(sharedCfg).Import(sharedConfig, sharedCatalog);
            Check(sharedImport.Changed && sharedImport.Models == 1 && sharedImport.Tiers == 1,
                  "shared model imports one model-global tier");
            Check(sharedImport.Diagnostics.Any(d => d.Kind == CatalogDiagnosticKind.Parameter &&
                      d.Message.Contains("口径不同") && d.Message.Contains("llama_cpu") &&
                      d.Message.Contains("llama_cuda") && d.Message.Contains("未用")),
                  "shared model engine flag conflict diagnosed without overwrite");
            var sharedAfter = new Config
            {
                EngineDir = sharedRoot, ModelDir = sharedModelDir, TemplateDir = sharedRoot,
                Engines = sharedConfig.Engines, ParamProfiles = sharedCfg.Current.ParamProfiles,
            };
            var sharedScan = new CatalogService().Scan(sharedAfter, 4);
            var cpuEngine = sharedScan.Engines.Single(e => e.Name == "llama_cpu");
            var cudaEngine = sharedScan.Engines.Single(e => e.Name == "llama_cuda");
            var cpuRead = ParamSelectionReader.Read(new ParamService(), sharedCfg, cpuEngine,
                sharedScan.ModelsFor("llama_cpu").Single(), "", sharedModelDir, sharedRoot,
                sharedScan.ModelFormats, "默认");
            var cudaRead = ParamSelectionReader.Read(new ParamService(), sharedCfg, cudaEngine,
                sharedScan.ModelsFor("llama_cuda").Single(), "", sharedModelDir, sharedRoot,
                sharedScan.ModelFormats, "默认");
            Check(cpuRead.Plan?.Arguments.SequenceEqual(new[] { sharedModel, "--ctx", "4096", "--port", "8090" }) == true,
                  "CPU positional gguf launch args stay correct");
            Check(cudaRead.Plan?.Arguments.SequenceEqual(new[] { "-m", sharedModel, "--ctx", "4096", "--port", "8090" }) == true,
                  "CUDA flag gguf launch args stay correct");

            // 目录/模型尚未就绪时不得把空「参数档」写死，否则后续扫描永远不再自动导入。
            var emptyRoot = Path.Combine(root, "empty");
            Directory.CreateDirectory(emptyRoot);
            var emptyCfg = new ConfigService(emptyRoot, emptyRoot);
            var emptyCatalog = new CatalogService().Scan(new Config
            {
                EngineDir = Path.Combine(emptyRoot, "engines"),
                ModelDir = Path.Combine(emptyRoot, "models"),
                TemplateDir = emptyRoot,
            }, 99);
            var noModels = new ParamImportService(emptyCfg).EnsureImported(new Config { ParamProfiles = null }, emptyCatalog);
            Check(noModels is { Changed: false, Models: 0 } && emptyCfg.Current.ParamProfiles is null,
                "empty catalog does not persist empty profiles");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("ParamImportService selftest failed: " + name);
    }
}
