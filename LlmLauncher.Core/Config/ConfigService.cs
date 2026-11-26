using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LlmLauncher.Core;

/// <summary>config.json 的强类型映射。</summary>
public sealed class Config
{
    [JsonPropertyName("引擎目录")] public string EngineDir { get; set; } = string.Empty;
    [JsonPropertyName("模型目录")] public string ModelDir { get; set; } = string.Empty;
    [JsonPropertyName("模板目录")] public string TemplateDir { get; set; } = string.Empty;
    [JsonPropertyName("引擎")]     public Dictionary<string, EngineConfig> Engines { get; set; } = new();
    [JsonPropertyName("模型")]     public Dictionary<string, ModelConfig>  Models  { get; set; } = new();
    [JsonPropertyName("测速")]     public BenchmarkConfig Benchmark { get; set; } = new();
}

public sealed class ModelConfig
{
    [JsonPropertyName("环境变量")] public Dictionary<string, string> EnvVars { get; set; } = new();
}

/// <summary>「测速」节点（可选，缺省即默认值）。口径对齐 NInfer 复现白皮书 §8.5「短测」（外部文档，未入库）：
/// 数数字语料（可预测输出 ⇒ 投机头 mtp/dflash2 全速发挥）+ 1000 token 出 + temperature 0 +
/// 关思考——散文/思考题面实测会把 decode 拉低 3~6 倍（投机接受率 91.5% vs 28.8%）。
/// prompt 非空 = 自定义语料（测速窗「自定义」勾选项）；model 缺省不发给引擎
/// （llama-server 收到不匹配的 model 名会 404）；reasoningEffort 空 = 不发该字段；
/// rounds = 每场景正式轮数（预热 1 轮自动丢弃）；timeoutSeconds 防挂死。</summary>
public sealed class BenchmarkConfig
{
    [JsonPropertyName("prompt")]          public string Prompt { get; set; } = string.Empty;
    [JsonPropertyName("maxTokens")]       public int MaxTokens { get; set; } = 1000;
    [JsonPropertyName("model")]           public string Model { get; set; } = string.Empty;
    [JsonPropertyName("reasoningEffort")] public string ReasoningEffort { get; set; } = "none";
    [JsonPropertyName("rounds")]          public int Rounds { get; set; } = 3;
    [JsonPropertyName("timeoutSeconds")]  public int TimeoutSeconds { get; set; } = 300;
    /// <summary>bench-history.csv 只保留最近多少次运行（0 = 不裁）。</summary>
    [JsonPropertyName("historyRuns")]     public int HistoryRuns { get; set; } = 10;
}

public sealed class EngineConfig
{
    [JsonPropertyName("显示名")]   public string Display { get; set; } = string.Empty;
    [JsonPropertyName("模型格式")] public string ModelFormat { get; set; } = string.Empty;   // gguf / ninfer
    [JsonPropertyName("exe名")]    public string ExeName { get; set; } = string.Empty;       // 搜索用：llama-server.exe
    [JsonPropertyName("exe路径")]  public string ExePath { get; set; } = string.Empty;       // 显式指定优先；可空
    [JsonIgnore] public bool ExePathInvalid { get; set; }
    [JsonPropertyName("模型参数")] public string ModelArgFlag { get; set; } = string.Empty;  // "-m" 或 ""（位置参数）
    [JsonPropertyName("模型参数模式")] public string ModelParameterMode { get; set; } = string.Empty;
    [JsonPropertyName("默认参数")] public List<string> DefaultArgs { get; set; } = new();
    /// <summary>辅助模型前缀（如 "mmproj-"）：模型枚举排除此前缀的文件。可空，空 = 不排除。</summary>
    [JsonPropertyName("辅助模型前缀")] public string AuxModelPrefix { get; set; } = string.Empty;
    /// <summary>日志族 "llama"/"ninfer"/"strata"/"basalt"。可空，空 = 按模型格式推断。</summary>
    [JsonPropertyName("日志族")] public string LogFamily { get; set; } = string.Empty;
    [JsonPropertyName("流式用量")] public bool? SupportsStreamUsage { get; set; }
    [JsonPropertyName("metrics格式")] public string MetricsMode { get; set; } = string.Empty;
    [JsonPropertyName("网页对话")] public bool? WebUiEnabled { get; set; }
    [JsonPropertyName("网页对话路径")] public string WebUiPath { get; set; } = "/";
    [JsonPropertyName("引擎版本")] public string VersionTag { get; set; } = string.Empty;
    [JsonPropertyName("额外模型参数")] public List<string> ExtraModelFlags { get; set; } = new();
    [JsonPropertyName("路径参数")] public List<string> ExtraPathValueFlags { get; set; } = new();
}

public sealed record ConfigLoadSnapshot(
    Config Config,
    IReadOnlyList<CatalogDiagnostic> Diagnostics)
{
    internal RuntimeOverrideSnapshot? RuntimeOverrides { get; init; }
}

public sealed record ModelEnvReadResult(
    IReadOnlyDictionary<string, string> Environment,
    IReadOnlyList<CatalogDiagnostic> Diagnostics);

public sealed record ModelEnvSaveResult(
    bool Success,
    IReadOnlyList<CatalogDiagnostic> Diagnostics,
    CatalogDiagnostic? MigrationNotice = null);

public sealed record ConfigApplyResult(
    bool Applied,
    CatalogDiagnostic? Diagnostic = null);

/// <summary>config.json 的只读加载，以及独立 runtime-overrides.json 的模型环境变量读写。
/// <para><b>线程约定</b>：<see cref="Current"/> 以引用整体替换；配置重载、环境变量读写与运行覆盖
/// 的读-改-写共用一把进程内锁，运行覆盖文件另用锁文件串行化跨进程写入。诊断随操作结果返回，
/// 不再保存在服务字段里。</para></summary>
public sealed class ConfigService
{
    private readonly object _gate = new();
    private readonly RuntimeOverrideStore _runtimeOverrides;
    private DirectoryOverrides _directoryOverrides = new();
    private bool _legacyMigrationNoticeAdded;

    private static readonly JsonSerializerOptions Options = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,  // 允许 config.json 写 // 注释
        AllowTrailingCommas = true,
    };

    /// <summary>路径基准 = 含 config.json 的目录（相对路径按它展开）；测试可注入临时目录</summary>
    public string AppRoot { get; }

    /// <summary>读取结果（读失败时是空配置 + Warnings，不抛异常）</summary>
    public Config Current { get; private set; } = new();

    public string ConfigPath => Path.Combine(AppRoot, "config.json");

    /// <summary>模型环境变量等运行覆盖；程序只写此文件，不改写 config.json。</summary>
    public string RuntimeOverridesPath => _runtimeOverrides.FilePath;

    public ConfigService(string? appRoot = null)
    {
        AppRoot = string.IsNullOrWhiteSpace(appRoot) ? FindRoot(AppContext.BaseDirectory) : appRoot;
        _runtimeOverrides = new RuntimeOverrideStore(AppRoot);
        Reload();
    }

    /// <summary>定位**唯一一份** config.json：exe 所在目录优先（发布态），
    /// 否则从 exe 目录逐级向上找（开发态 exe 在 bin/ 下，配置留在工程目录）。
    /// 都没找到则回退 startDir —— Load() 会给出「未找到配置文件」警告。</summary>
    internal static string FindRoot(string startDir)
    {
        for (var dir = new DirectoryInfo(startDir); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "config.json")))
                return dir.FullName;
        }
        return startDir;
    }

    /// <summary>重新读取 config.json（刷新按钮调用）；清空旧警告后再加载。</summary>
    public void Reload()
    {
        var snapshot = LoadSnapshot();
        ApplySnapshot(snapshot);
    }

    /// <summary>Reads config without publishing it; runtime overrides reload only at apply time.</summary>
    public ConfigLoadSnapshot LoadSnapshot()
    {
        lock (_gate)
        {
            var diagnostics = new List<CatalogDiagnostic>();
            var runtimeOverrides = _runtimeOverrides.LoadSnapshot();
            var config = Load(diagnostics, runtimeOverrides.Directories);
            return new ConfigLoadSnapshot(config, diagnostics.ToArray())
            {
                RuntimeOverrides = runtimeOverrides,
            };
        }
    }

    /// <summary>Publishes config and its candidate runtime overrides atomically for readers.</summary>
    public ConfigApplyResult ApplySnapshot(ConfigLoadSnapshot snapshot)
    {
        lock (_gate)
        {
            CatalogDiagnostic? diagnostic = null;
            if (snapshot.RuntimeOverrides != null)
            {
                if (!_runtimeOverrides.TryApplySnapshot(snapshot.RuntimeOverrides, out var warning))
                {
                    diagnostic = new CatalogDiagnostic(
                        CatalogDiagnosticKind.Config,
                        warning ?? "运行覆盖候选已失效，本次刷新未提交");
                    return new ConfigApplyResult(false, diagnostic);
                }
                if (!string.IsNullOrWhiteSpace(warning))
                    diagnostic = new CatalogDiagnostic(CatalogDiagnosticKind.Config, warning);
            }

            Current = snapshot.Config;
            _directoryOverrides = snapshot.RuntimeOverrides?.Directories?.Clone() ?? new DirectoryOverrides();
            return new ConfigApplyResult(true, diagnostic);
        }
    }

    /// <summary>当前生效的目录运行覆盖（全空 = 三个目录都走 config.json）。</summary>
    public DirectoryOverrides GetDirectoryOverrides()
    {
        lock (_gate) return _directoryOverrides.Clone();
    }

    /// <summary>写 runtime-overrides.json 的「目录」节点（空值 = 删除该键，全空 = 删节点）；
    /// config.json 不改写，写入后要重新加载（刷新）才生效。</summary>
    public bool SaveDirectoryOverrides(DirectoryOverrides directories, out string? error)
    {
        lock (_gate) return _runtimeOverrides.SaveDirectories(directories, out error);
    }

    private Config Load(List<CatalogDiagnostic> diagnostics, DirectoryOverrides? directoryOverrides)
    {
        if (!File.Exists(ConfigPath))
        {
            diagnostics.Add(new CatalogDiagnostic(
                CatalogDiagnosticKind.Config, $"未找到配置文件：{ConfigPath}", ConfigPath));
            return new Config();
        }

        Config cfg;
        try
        {
            cfg = JsonSerializer.Deserialize<Config>(File.ReadAllText(ConfigPath), Options) ?? new Config();
        }
        catch (Exception ex)
        {
            diagnostics.Add(new CatalogDiagnostic(
                CatalogDiagnosticKind.Config, $"config.json 解析失败（已按空配置继续）：{ex.Message}", ConfigPath));
            return new Config();
        }

        try
        {
            NormalizeConfig(cfg, diagnostics);
            ApplyDirectoryOverrides(cfg, directoryOverrides, diagnostics);
        }
        catch (Exception ex)
        {
            diagnostics.Add(new CatalogDiagnostic(
                CatalogDiagnosticKind.Config, $"config.json 归一化失败（已按空配置继续）：{ex.Message}", ConfigPath));
            return new Config();
        }
        return cfg;
    }

    private void NormalizeConfig(Config cfg, List<CatalogDiagnostic> diagnostics)
    {
        cfg.EngineDir   = ResolveWithDiagnostic("引擎目录", cfg.EngineDir, diagnostics);
        cfg.ModelDir    = ResolveWithDiagnostic("模型目录", cfg.ModelDir, diagnostics);
        cfg.TemplateDir = ResolveWithDiagnostic("模板目录", cfg.TemplateDir, diagnostics);

        // null 节点兜底：JSON 显式写 null 会把属性置 null（绕过默认值），
        // 否则下游 foreach / AddRange 抛 NReferenceException/ArgumentNullException。
        cfg.Engines ??= new();
        foreach (var kv in cfg.Engines)
        {
            if (kv.Value == null) continue;              // {"引擎":{"x":null}} 不崩
            var hadExplicitPath = !string.IsNullOrWhiteSpace(kv.Value.ExePath);
            kv.Value.ExePath = ResolveWithDiagnostic(
                $"引擎 {kv.Key} 的 exe路径", kv.Value.ExePath, diagnostics, out var invalidPath);
            kv.Value.ExePathInvalid = hadExplicitPath && invalidPath;
            kv.Value.ModelFormat = Normalize(kv.Value.ModelFormat);
            kv.Value.ModelArgFlag = (kv.Value.ModelArgFlag ?? string.Empty).Trim();
            kv.Value.ModelParameterMode = Normalize(kv.Value.ModelParameterMode);
            if (kv.Value.ModelParameterMode.Length == 0) kv.Value.ModelParameterMode = "auto";
            if (kv.Value.ModelParameterMode is not ("auto" or "flag" or "positional" or "config"))
            {
                diagnostics.Add(new CatalogDiagnostic(
                    CatalogDiagnosticKind.Config,
                    $"引擎 {kv.Key}：模型参数模式 \"{kv.Value.ModelParameterMode}\" 不是 auto/flag/positional/config，按 auto 继续",
                    Engine: kv.Key));
                kv.Value.ModelParameterMode = "auto";
            }
            if (kv.Value.ModelParameterMode is "flag" or "config" &&
                string.IsNullOrWhiteSpace(kv.Value.ModelArgFlag))
            {
                diagnostics.Add(new CatalogDiagnostic(
                    CatalogDiagnosticKind.Config,
                    $"引擎 {kv.Key}：模型参数模式 {kv.Value.ModelParameterMode} 缺少模型参数 flag，按 auto 继续",
                    Engine: kv.Key));
                kv.Value.ModelParameterMode = "auto";
            }
            kv.Value.DefaultArgs ??= new();              // {"默认参数":null} 不崩
            // T6 两个可选键：缺省保持旧行为（不排除辅助文件 / 按格式推断族）。
            kv.Value.AuxModelPrefix = (kv.Value.AuxModelPrefix ?? string.Empty).Trim();
            kv.Value.LogFamily = Normalize(kv.Value.LogFamily);
            if (kv.Value.LogFamily.Length > 0 &&
                kv.Value.LogFamily is not ("none" or "llama" or "ninfer" or "strata" or "basalt"))
            {
                diagnostics.Add(new CatalogDiagnostic(
                    CatalogDiagnosticKind.Config,
                    $"引擎 {kv.Key}：日志族 \"{kv.Value.LogFamily}\" 不是 none/llama/ninfer/strata/basalt，按 none（不解析实时日志）继续",
                    Engine: kv.Key));
                kv.Value.LogFamily = "none";
            }

            kv.Value.MetricsMode = Normalize(kv.Value.MetricsMode);
            if (kv.Value.MetricsMode.Length > 0 &&
                kv.Value.MetricsMode is not ("auto" or "none" or "strata" or "basalt" or "prometheus"))
            {
                diagnostics.Add(new CatalogDiagnostic(
                    CatalogDiagnosticKind.Config,
                    $"引擎 {kv.Key}：metrics格式 \"{kv.Value.MetricsMode}\" 不是 auto/none/strata/basalt/prometheus，按 auto 继续",
                    Engine: kv.Key));
                kv.Value.MetricsMode = "auto";
            }

            kv.Value.WebUiPath = string.IsNullOrWhiteSpace(kv.Value.WebUiPath)
                ? "/" : kv.Value.WebUiPath.Trim();
            kv.Value.VersionTag = (kv.Value.VersionTag ?? string.Empty).Trim();
            kv.Value.ExtraModelFlags = NormalizeFlags(kv.Value.ExtraModelFlags);
            kv.Value.ExtraPathValueFlags = NormalizeFlags(kv.Value.ExtraPathValueFlags);
        }

        cfg.Models ??= new();
        foreach (var kv in cfg.Models)
        {
            if (kv.Value == null) continue;              // {"模型":{"x":null}} 不崩
            kv.Value.EnvVars ??= new();                  // {"环境变量":null} 不崩
        }

        cfg.Benchmark ??= new();                         // {"测速":null} 不崩（属性初始化器挡不住显式 null）
    }

    /// <summary>运行覆盖优先于 config.json；覆盖路径不存在/无效时回落 config 值并出一条诊断。</summary>
    private void ApplyDirectoryOverrides(
        Config cfg, DirectoryOverrides? overrides, List<CatalogDiagnostic> diagnostics)
    {
        if (overrides == null || overrides.IsEmpty) return;
        ApplyDirectoryOverride("引擎目录", overrides.EngineDir, v => cfg.EngineDir = v, diagnostics);
        ApplyDirectoryOverride("模型目录", overrides.ModelDir, v => cfg.ModelDir = v, diagnostics);
    }

    private void ApplyDirectoryOverride(
        string label, string? value, Action<string> apply, List<CatalogDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(value)) return;

        string resolved;
        try
        {
            resolved = Resolve(value.Trim());
        }
        catch (Exception ex)
        {
            diagnostics.Add(new CatalogDiagnostic(
                CatalogDiagnosticKind.Config,
                $"运行覆盖里的「{label}」路径无效（已回落 config.json）：{ex.Message}"));
            return;
        }

        if (!Directory.Exists(resolved))
        {
            diagnostics.Add(new CatalogDiagnostic(
                CatalogDiagnosticKind.Config,
                $"运行覆盖里的「{label}」不存在（已回落 config.json）：{resolved}"));
            return;
        }

        apply(resolved);
    }

    private static List<string> NormalizeFlags(List<string>? values)
    {
        if (values == null) return new List<string>();
        return values
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private string ResolveWithDiagnostic(
        string label, string value, List<CatalogDiagnostic> diagnostics,
        out bool invalid)
    {
        invalid = false;
        try
        {
            return Resolve(value);
        }
        catch (Exception ex)
        {
            invalid = true;
            diagnostics.Add(new CatalogDiagnostic(
                CatalogDiagnosticKind.Config,
                $"config.json 的「{label}」路径无效（已按空值继续）：{ex.Message}"));
            return string.Empty;
        }
    }

    private string ResolveWithDiagnostic(
        string label, string value, List<CatalogDiagnostic> diagnostics) =>
        ResolveWithDiagnostic(label, value, diagnostics, out _);

    /// <summary>"gguf" / ".GGUF" → "gguf"；空串保持空。</summary>
    public static string Normalize(string format) =>
        string.IsNullOrWhiteSpace(format) ? string.Empty
        : format.Trim().TrimStart('.').ToLowerInvariant();

    /// <summary>相对路径按 AppRoot 展开成绝对路径；空串原样返回。</summary>
    public string Resolve(string s) =>
        string.IsNullOrWhiteSpace(s) ? string.Empty
        : Path.IsPathRooted(s) ? s
        : Path.GetFullPath(Path.Combine(AppRoot, s));

    private static readonly IReadOnlyDictionary<string, string> EmptyEnv = new Dictionary<string, string>();

    /// <summary>模型在 config.json「模型」节点的键 = 相对 模型目录 的路径（/ 分隔、含扩展名），
    /// 与磁盘文件一一对应，换根目录也不串键。</summary>
    public static string ModelKey(string modelDir, string modelPath) =>
        string.IsNullOrWhiteSpace(modelDir) ? modelPath.Replace('\\', '/')
        : Path.GetRelativePath(modelDir, modelPath).Replace('\\', '/');

    /// <summary>读某模型配置的环境变量。runtime-overrides.json 中存在的键优先（空对象也优先），
    /// 未覆盖时只读兼容 config.json 旧「模型」节点；都未配置 → 空字典。</summary>
    public ModelEnvReadResult ReadModelEnv(string modelPath)
    {
        lock (_gate)
        {
            try
            {
                var cfg = Current;
                var key = ModelKey(cfg.ModelDir, modelPath);
                if (_runtimeOverrides.TryGetModelEnv(key, out var runtimeEnv))
                    return new ModelEnvReadResult(runtimeEnv, Array.Empty<CatalogDiagnostic>());

                if (cfg.Models.TryGetValue(key, out var mc) &&
                    mc?.EnvVars is { Count: > 0 })
                    return new ModelEnvReadResult(mc.EnvVars, Array.Empty<CatalogDiagnostic>());
                return new ModelEnvReadResult(EmptyEnv, Array.Empty<CatalogDiagnostic>());
            }
            catch (Exception ex)
            {
                return new ModelEnvReadResult(
                    EmptyEnv,
                    new[]
                    {
                        new CatalogDiagnostic(
                            CatalogDiagnosticKind.Config,
                            $"读取模型环境变量失败（已按空值继续）：{ex.Message}"),
                    });
            }
        }
    }

    /// <summary>把模型环境变量原子写入 runtime-overrides.json；config.json 永不改写。
    /// env 为空 → 保留空覆盖节点，用来屏蔽旧 config 中该模型的环境变量。</summary>
    public ModelEnvSaveResult SaveModelEnv(string modelPath, IReadOnlyDictionary<string, string> env)
    {
        lock (_gate)
        {
            try
            {
                var cfg = Current;
                var key = ModelKey(cfg.ModelDir, modelPath);
                var hasLegacyEnv = cfg.Models.TryGetValue(key, out var legacy) &&
                                   legacy?.EnvVars is { Count: > 0 };

                if (!_runtimeOverrides.SaveModelEnv(key, env, out var error))
                {
                    return new ModelEnvSaveResult(
                        false,
                        new[]
                        {
                            new CatalogDiagnostic(
                                CatalogDiagnosticKind.Config,
                                $"runtime-overrides.json 写入失败：{error}"),
                        });
                }

                CatalogDiagnostic? migration = null;
                if (!_legacyMigrationNoticeAdded && hasLegacyEnv)
                {
                    migration = new CatalogDiagnostic(
                        CatalogDiagnosticKind.Config,
                        "环境变量已改存 runtime-overrides.json；config.json 旧「模型」节点仍保留，"
                        + "但今后不再自动更新。");
                    _legacyMigrationNoticeAdded = true;
                }
                return new ModelEnvSaveResult(
                    true, Array.Empty<CatalogDiagnostic>(), migration);
            }
            catch (Exception ex)
            {
                return new ModelEnvSaveResult(
                    false,
                    new[]
                    {
                        new CatalogDiagnostic(
                            CatalogDiagnosticKind.Config,
                            $"runtime-overrides.json 写入失败：{ex.Message}"),
                    });
            }
        }
    }

    internal static void RunSelfTest()
    {
        var name = "llm-launcher-config-selftest-" + Guid.NewGuid().ToString("N");
        var root = Path.Combine(Path.GetTempPath(), name);
        try
        {
            Directory.CreateDirectory(root);
        }
        catch
        {
            root = Path.Combine(AppContext.BaseDirectory, name);
            Directory.CreateDirectory(root);
        }
        var modelDir = Path.Combine(root, "models");
        var modelPath = Path.Combine(modelDir, "selftest.gguf");
        var configPath = Path.Combine(root, "config.json");
        try
        {
            Directory.CreateDirectory(modelDir);
            File.WriteAllBytes(modelPath, Array.Empty<byte>());

            var cfg = new
            {
                模型目录 = modelDir,
                引擎 = new Dictionary<string, object>
                {
                    ["selftest"] = new
                    {
                        显示名 = "selftest",
                        模型格式 = "gguf",
                        exe名 = "selftest.exe",
                        模型参数 = "--load",
                        模型参数模式 = "config",
                        日志族 = "none",
                        流式用量 = false,
                        metrics格式 = "none",
                        网页对话 = false,
                        网页对话路径 = "chat",
                        引擎版本 = "test-v1",
                        额外模型参数 = new[] { "--load-file" },
                        路径参数 = new[] { "--vision" },
                    },
                },
                模型 = new Dictionary<string, object>
                {
                    ["selftest.gguf"] = new
                    {
                        环境变量 = new Dictionary<string, string> { ["LEGACY"] = "old" },
                    },
                },
            };
            File.WriteAllText(configPath, JsonSerializer.Serialize(cfg));
            var before = File.ReadAllBytes(configPath);

            var svc = new ConfigService(root);
            var engineCfg = svc.Current.Engines["selftest"];
            Check(engineCfg.ModelParameterMode == "config" && engineCfg.LogFamily == "none" &&
                  engineCfg.SupportsStreamUsage == false && engineCfg.MetricsMode == "none" &&
                  engineCfg.WebUiEnabled == false && engineCfg.WebUiPath == "chat" &&
                  engineCfg.VersionTag == "test-v1" &&
                  engineCfg.ExtraModelFlags.SequenceEqual(new[] { "--load-file" }) &&
                  engineCfg.ExtraPathValueFlags.SequenceEqual(new[] { "--vision" }),
                  "engine capability config parsed");
            var legacy = svc.ReadModelEnv(modelPath).Environment;
            Check(legacy.TryGetValue("LEGACY", out var old) && old == "old", "legacy env fallback");

            Check(svc.SaveModelEnv(modelPath,
                new Dictionary<string, string> { ["NEW"] = "1" }).Success, "runtime override save");
            Check(File.ReadAllBytes(configPath).SequenceEqual(before), "config stays byte-identical");
            var runtime = svc.ReadModelEnv(modelPath).Environment;
            Check(runtime.TryGetValue("NEW", out var value) && value == "1", "runtime override priority");
            Check(!runtime.ContainsKey("LEGACY"), "runtime override replaces legacy group");

            Check(svc.SaveModelEnv(modelPath, new Dictionary<string, string>()).Success,
                  "empty override save");
            Check(svc.ReadModelEnv(modelPath).Environment.Count == 0, "empty override masks legacy");
            Check(File.Exists(svc.RuntimeOverridesPath + ".bak"), "runtime override backup");
            Check(File.ReadAllBytes(configPath).SequenceEqual(before), "config unchanged after empty override");

            var staleCandidate = svc.LoadSnapshot();
            Check(svc.SaveModelEnv(modelPath,
                new Dictionary<string, string> { ["LATEST"] = "yes" }).Success,
                "latest runtime override saved");
            var staleApply = svc.ApplySnapshot(staleCandidate);
            Check(!staleApply.Applied &&
                  staleApply.Diagnostic is { Kind: CatalogDiagnosticKind.Config },
                  "stale runtime candidate rejected");
            Check(svc.ReadModelEnv(modelPath).Environment.TryGetValue("LATEST", out var latest) &&
                  latest == "yes", "latest runtime override retained");

            var altModelDir = Path.Combine(root, "models-alt");
            Directory.CreateDirectory(altModelDir);
            Check(svc.Current.ModelDir == modelDir, "model dir from config");
            Check(svc.SaveDirectoryOverrides(new DirectoryOverrides { ModelDir = altModelDir }, out _),
                  "directory override save");
            svc.Reload();
            Check(svc.Current.ModelDir == altModelDir, "directory override applied");
            Check(File.ReadAllBytes(configPath).SequenceEqual(before), "config unchanged after dir override");

            var missingDir = Path.Combine(root, "models-missing");
            Check(svc.SaveDirectoryOverrides(new DirectoryOverrides { ModelDir = missingDir }, out _),
                  "missing directory override persisted");
            var dirFallback = svc.LoadSnapshot();
            Check(dirFallback.Config.ModelDir == modelDir, "missing directory override falls back to config");
            Check(dirFallback.Diagnostics.Any(d => d.Message.Contains("运行覆盖里的「模型目录」不存在")),
                  "missing directory override reported");

            Check(svc.SaveDirectoryOverrides(new DirectoryOverrides(), out _), "directory override clear");
            svc.Reload();
            Check(svc.Current.ModelDir == modelDir && svc.GetDirectoryOverrides().IsEmpty,
                  "directory override cleared");

            const string broken = "{ broken json";
            File.WriteAllText(svc.RuntimeOverridesPath, broken);
            var corrupt = new ConfigService(root);
            Check(corrupt.ReadModelEnv(modelPath).Environment.TryGetValue("LEGACY", out var fallback) &&
                  fallback == "old",
                  "corrupt override falls back to legacy");
            Check(!corrupt.SaveModelEnv(modelPath,
                new Dictionary<string, string> { ["SHOULD_NOT_WRITE"] = "1" }).Success,
                  "corrupt override refuses overwrite");
            Check(File.ReadAllText(svc.RuntimeOverridesPath) == broken, "corrupt override preserved");

        // 电费积分（EnergyMeter）：瓦 × 小时 = Wh。采样按 10 s 一次（未超 30 s 断档阈值）；
        // 某一路没读数就不计那一路；间隔超阈值的断档整段不计。
        var meter = new EnergyMeter();
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
        meter.Sample(200, 100, t0);   // 首帧只定基线，不累加
        for (var i = 1; i <= 360; i++) meter.Sample(200, 100, t0.AddSeconds(10 * i));
        Check(Math.Abs(meter.GpuWh - 200) < 0.001 && Math.Abs(meter.CpuWh - 100) < 0.001,
            "energy: 200 W GPU + 100 W CPU for one hour");
        for (var i = 1; i <= 6; i++) meter.Sample(200, null, t0.AddSeconds(3600 + 10 * i));
        Check(Math.Abs(meter.GpuWh - (200 + 200 / 60.0)) < 0.001 && Math.Abs(meter.CpuWh - 100) < 0.001,
            "energy: cpu without reading is not counted");
        meter.Sample(200, 100, t0.AddSeconds(4200));
        Check(meter.Gaps == 1 && Math.Abs(meter.GpuWh - (200 + 200 / 60.0)) < 0.001,
            "energy: sampling gap is not counted");
        meter.Restore(12.5, 3.5, 60, 2);
        Check(Math.Abs(meter.TotalWh - 16) < 0.001 && meter.HasReading && meter.Gaps == 2,
            "energy: restore last session");
        meter.Sample(200, 100, t0.AddSeconds(4240));   // 重启后首帧只定基线，不把停机期间算进去
        Check(Math.Abs(meter.TotalWh - 16) < 0.001, "energy: restore does not continue gap");
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("ConfigService selftest failed: " + name);
    }
}
