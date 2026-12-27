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

        foreach (var engine in catalog.Engines)
        {
            if (engine.ModelIsConfigFile) continue;
            foreach (var model in catalog.ModelsFor(engine.Name))
            {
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
                var key = ConfigService.ModelKey(modelRoot, model.Path);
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
