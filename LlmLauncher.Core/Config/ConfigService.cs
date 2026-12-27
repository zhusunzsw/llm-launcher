using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    [JsonPropertyName("日志")]     public LoggingConfig Logging { get; set; } = new();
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
    private readonly string? _migrationWarning;

    private static readonly JsonSerializerOptions Options = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,  // 允许 config.json 写 // 注释
        AllowTrailingCommas = true,
    };

    /// <summary>路径基准 = 含 config.json 的目录（相对路径按它展开）；测试可注入临时目录</summary>
    public string AppRoot { get; }

    /// <summary>程序自生状态的生效根目录；迁移失败时回退到 AppRoot（旧位置）。</summary>
    public string StateRoot { get; }

    /// <summary>读取结果（读失败时是空配置 + Warnings，不抛异常）</summary>
    public Config Current { get; private set; } = new();

    public string ConfigPath => Path.Combine(AppRoot, "config.json");

    /// <summary>模型环境变量等运行覆盖；程序只写此文件，不改写 config.json。</summary>
    public string RuntimeOverridesPath => _runtimeOverrides.FilePath;

    /// <summary>日志设置保存成功且 Current.Logging 已更新后触发。</summary>
    public event Action? LoggingSettingsChanged;

    /// <summary>返回当前生效日志设置的深拷贝，调用方修改它不会影响配置服务。</summary>
    public LoggingConfig GetLoggingSettings()
    {
        lock (_gate) return Current.Logging.Clone();
    }

    public ConfigService(string? appRoot = null, string? stateRoot = null)
    {
        AppRoot = string.IsNullOrWhiteSpace(appRoot) ? FindRoot(AppContext.BaseDirectory) : appRoot;
        var target = string.IsNullOrWhiteSpace(stateRoot) ? StateDirectory.Root : stateRoot;
        _migrationWarning = StateDirectory.Migrate(AppRoot, target);
        StateRoot = _migrationWarning is null ? target : AppRoot;
        _runtimeOverrides = new RuntimeOverrideStore(StateRoot);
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
            if (_migrationWarning is not null)
                diagnostics.Add(new CatalogDiagnostic(CatalogDiagnosticKind.Config, _migrationWarning));
            var runtimeOverrides = _runtimeOverrides.LoadSnapshot();
            if (!string.IsNullOrWhiteSpace(runtimeOverrides.Warning))
                diagnostics.Add(new CatalogDiagnostic(CatalogDiagnosticKind.Config, runtimeOverrides.Warning));
            var config = Load(diagnostics, runtimeOverrides);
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

            var config = snapshot.Config;
            Current = new Config
            {
                EngineDir = config.EngineDir,
                ModelDir = config.ModelDir,
                TemplateDir = config.TemplateDir,
                Engines = config.Engines,
                Models = config.Models,
                Benchmark = config.Benchmark,
                Logging = config.Logging?.Clone() ?? new LoggingConfig(),
            };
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

    /// <summary>归一化并保存日志设置到 runtime-overrides.json；config.json 永不改写。</summary>
    public bool SaveLoggingSettings(LoggingConfig settings, out string? error)
    {
        Action? changed = null;
        lock (_gate)
        {
            error = null;
            if (settings == null)
            {
                error = "日志配置不能为 null";
                return false;
            }

            var normalized = NormalizeLogging(settings.Clone(), new List<CatalogDiagnostic>());
            if (!_runtimeOverrides.SaveLogging(normalized, out error))
                return false;

            Current.Logging = normalized.Clone();
            changed = LoggingSettingsChanged;
        }

        if (changed != null)
        {
            foreach (Action handler in changed.GetInvocationList())
            {
                try { handler(); }
                catch { /* 一个订阅方失败不能改变已完成的持久化结果。 */ }
            }
        }
        return true;
    }

    private Config Load(List<CatalogDiagnostic> diagnostics, RuntimeOverrideSnapshot? runtimeOverrides)
    {
        if (!File.Exists(ConfigPath))
        {
            diagnostics.Add(new CatalogDiagnostic(
                CatalogDiagnosticKind.Config, $"未找到配置文件：{ConfigPath}", ConfigPath));
            var empty = new Config();
            ApplyLoggingOverride(empty, runtimeOverrides, diagnostics);
            return empty;
        }

        Config cfg;
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(ConfigPath), documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            }) as JsonObject ?? throw new InvalidDataException("config.json 根节点不是 JSON 对象");

            // 日志节点单独反序列化：字段类型写坏时只回落日志默认值，不拖垮引擎/模型/目录。
            var loggingNode = root["日志"];
            root.Remove("日志");
            cfg = root.Deserialize<Config>(Options) ?? new Config();
            if (loggingNode is JsonObject loggingObject)
            {
                try
                {
                    cfg.Logging = loggingObject.Deserialize<LoggingConfig>(Options) ?? new LoggingConfig();
                }
                catch (Exception ex)
                {
                    cfg.Logging = new LoggingConfig();
                    diagnostics.Add(new CatalogDiagnostic(
                        CatalogDiagnosticKind.Config,
                        $"config.json 的「日志」节点解析失败（已按默认值继续）：{ex.Message}", ConfigPath));
                }
            }
            else if (loggingNode != null)
            {
                cfg.Logging = new LoggingConfig();
                diagnostics.Add(new CatalogDiagnostic(
                    CatalogDiagnosticKind.Config,
                    "config.json 的「日志」节点不是 JSON 对象（已按默认值继续）", ConfigPath));
            }
        }
        catch (Exception ex)
        {
            diagnostics.Add(new CatalogDiagnostic(
                CatalogDiagnosticKind.Config, $"config.json 解析失败（已按空配置继续）：{ex.Message}", ConfigPath));
            var empty = new Config();
            ApplyLoggingOverride(empty, runtimeOverrides, diagnostics);
            return empty;
        }

        try
        {
            NormalizeConfig(cfg, diagnostics);
            ApplyDirectoryOverrides(cfg, runtimeOverrides?.Directories, diagnostics);
            ApplyLoggingOverride(cfg, runtimeOverrides, diagnostics);
        }
        catch (Exception ex)
        {
            diagnostics.Add(new CatalogDiagnostic(
                CatalogDiagnosticKind.Config, $"config.json 归一化失败（已按空配置继续）：{ex.Message}", ConfigPath));
            var empty = new Config();
            ApplyLoggingOverride(empty, runtimeOverrides, diagnostics);
            return empty;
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
        cfg.Logging ??= new LoggingConfig();             // {"日志":null} 不崩
        NormalizeLogging(cfg.Logging, diagnostics, "config.json 的「日志」");
    }

    private static void ApplyLoggingOverride(
        Config cfg, RuntimeOverrideSnapshot? overrides, List<CatalogDiagnostic> diagnostics)
    {
        if (overrides?.Logging == null) return;
        cfg.Logging = NormalizeLogging(
            overrides.Logging.Clone(), diagnostics, "runtime-overrides.json 的「日志」");
    }

    private static LoggingConfig NormalizeLogging(
        LoggingConfig logging, List<CatalogDiagnostic> diagnostics, string source = "日志设置")
    {
        if (logging.Engine == null)
            diagnostics.Add(new CatalogDiagnostic(
                CatalogDiagnosticKind.Config, $"{source}的「引擎」节点为 null，已按默认值继续"));
        if (logging.Software == null)
            diagnostics.Add(new CatalogDiagnostic(
                CatalogDiagnosticKind.Config, $"{source}的「软件」节点为 null，已按默认值继续"));
        if (logging.Crash == null)
            diagnostics.Add(new CatalogDiagnostic(
                CatalogDiagnosticKind.Config, $"{source}的「崩溃」节点为 null，已按默认值继续"));

        logging.Engine ??= new EngineLoggingConfig();
        logging.Software ??= new SoftwareLoggingConfig();
        logging.Crash ??= new CrashLoggingConfig();

        var before = logging.Clone();
        var defaults = new LoggingConfig();
        logging.Normalize();

        AddLoggingNormalizationDiagnostic(diagnostics, source, "引擎", "保留天数",
            before.Engine.RetentionDays, logging.Engine.RetentionDays, defaults.Engine.RetentionDays);
        AddLoggingNormalizationDiagnostic(diagnostics, source, "引擎", "单文件字节",
            before.Engine.MaxFileBytes, logging.Engine.MaxFileBytes, defaults.Engine.MaxFileBytes);
        AddLoggingNormalizationDiagnostic(diagnostics, source, "引擎", "总容量字节",
            before.Engine.MaxTotalBytes, logging.Engine.MaxTotalBytes, defaults.Engine.MaxTotalBytes);
        AddLoggingNormalizationDiagnostic(diagnostics, source, "引擎", "文件数上限",
            before.Engine.MaxFiles, logging.Engine.MaxFiles, defaults.Engine.MaxFiles);
        AddLoggingNormalizationDiagnostic(diagnostics, source, "软件", "保留天数",
            before.Software.RetentionDays, logging.Software.RetentionDays, defaults.Software.RetentionDays);
        AddLoggingNormalizationDiagnostic(diagnostics, source, "软件", "单文件字节",
            before.Software.MaxFileBytes, logging.Software.MaxFileBytes, defaults.Software.MaxFileBytes);
        AddLoggingNormalizationDiagnostic(diagnostics, source, "软件", "总容量字节",
            before.Software.MaxTotalBytes, logging.Software.MaxTotalBytes, defaults.Software.MaxTotalBytes);
        AddLoggingNormalizationDiagnostic(diagnostics, source, "软件", "文件数上限",
            before.Software.MaxFiles, logging.Software.MaxFiles, defaults.Software.MaxFiles);
        AddLoggingNormalizationDiagnostic(diagnostics, source, "崩溃", "保留份数",
            before.Crash.KeepFiles, logging.Crash.KeepFiles, defaults.Crash.KeepFiles);
        if (!string.Equals(before.Folder, logging.Folder, StringComparison.Ordinal))
            diagnostics.Add(new CatalogDiagnostic(
                CatalogDiagnosticKind.Config, $"{source}的「文件夹」含首尾空白，已归一为「{logging.Folder}」"));
        return logging;
    }

    private static void AddLoggingNormalizationDiagnostic(
        List<CatalogDiagnostic> diagnostics, string source, string category, string field,
        long before, long after, long defaultValue)
    {
        if (before == after) return;
        var fallback = after == defaultValue ? "默认值" : "有效值";
        diagnostics.Add(new CatalogDiagnostic(
            CatalogDiagnosticKind.Config,
            $"{source}的「{category}」{field}值 {before} 非法或相互冲突，已归一为{fallback} {after}"));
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

            var svc = new ConfigService(root, root);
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
            var altModelPath = Path.Combine(altModelDir, "selftest.gguf");
            File.WriteAllBytes(altModelPath, Array.Empty<byte>());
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
            var corrupt = new ConfigService(root, root);
            Check(corrupt.ReadModelEnv(modelPath).Environment.TryGetValue("LEGACY", out var fallback) &&
                  fallback == "old",
                  "corrupt override falls back to legacy");
            Check(!corrupt.SaveModelEnv(modelPath,
                new Dictionary<string, string> { ["SHOULD_NOT_WRITE"] = "1" }).Success,
                  "corrupt override refuses overwrite");
            Check(File.ReadAllText(svc.RuntimeOverridesPath) == broken, "corrupt override preserved");

            var defaultLoggingRoot = Path.Combine(root, "logging-default");
            Directory.CreateDirectory(defaultLoggingRoot);
            File.WriteAllText(Path.Combine(defaultLoggingRoot, "config.json"),
                JsonSerializer.Serialize(new { 模型目录 = modelDir }));
            var defaultLogging = new ConfigService(defaultLoggingRoot, defaultLoggingRoot).GetLoggingSettings();
            Check(!defaultLogging.Engine.Enabled && !defaultLogging.Software.Enabled && !defaultLogging.Crash.Enabled,
                  "logging defaults disabled");
            Check(defaultLogging.Folder.Length == 0, "logging folder default");

            var defaultLoggingConfigPath = Path.Combine(defaultLoggingRoot, "config.json");
            File.WriteAllText(defaultLoggingConfigPath, JsonSerializer.Serialize(new
            {
                模型目录 = modelDir,
                日志 = new LoggingConfig
                {
                    Engine = new EngineLoggingConfig { RetentionDays = 0, MaxFiles = 0 },
                    Software = new SoftwareLoggingConfig { MaxFileBytes = -1 },
                    Crash = new CrashLoggingConfig { KeepFiles = -1 },
                },
            }));
            var invalidLoggingSvc = new ConfigService(defaultLoggingRoot, defaultLoggingRoot);
            var normalizedLogging = invalidLoggingSvc.GetLoggingSettings();
            Check(normalizedLogging.Engine.RetentionDays == 14 && normalizedLogging.Engine.MaxFiles == 64 &&
                  normalizedLogging.Software.MaxFileBytes == 8L * 1024 * 1024 &&
                  normalizedLogging.Crash.KeepFiles == 5,
                  "invalid logging values fall back to defaults");
            Check(invalidLoggingSvc.LoadSnapshot().Diagnostics.Any(d =>
                      d.Message.Contains("保留天数") && d.Message.Contains("已归一")),
                  "invalid logging values reported");

            var malformedConfigLoggingRoot = Path.Combine(root, "logging-config-malformed");
            Directory.CreateDirectory(malformedConfigLoggingRoot);
            File.WriteAllText(Path.Combine(malformedConfigLoggingRoot, "config.json"),
                JsonSerializer.Serialize(new
                {
                    模型目录 = modelDir,
                    模型 = new Dictionary<string, object>
                    {
                        ["selftest.gguf"] = new { 环境变量 = new Dictionary<string, string> { ["KEEP"] = "yes" } },
                    },
                    日志 = new { 引擎 = new { 启用 = "not-a-bool" } },
                }));
            var malformedConfigLoggingSvc = new ConfigService(malformedConfigLoggingRoot, malformedConfigLoggingRoot);
            Check(malformedConfigLoggingSvc.Current.ModelDir == modelDir &&
                  malformedConfigLoggingSvc.ReadModelEnv(modelPath).Environment.TryGetValue("KEEP", out var configKeep) &&
                  configKeep == "yes",
                  "bad config logging does not break models or directories");
            Check(!malformedConfigLoggingSvc.Current.Logging.Engine.Enabled &&
                  malformedConfigLoggingSvc.LoadSnapshot().Diagnostics.Any(d =>
                      d.Message.Contains("config.json 的「日志」节点解析失败")),
                  "bad config logging falls back with diagnostic");

            var loggingRoot = Path.Combine(root, "logging-override");
            Directory.CreateDirectory(loggingRoot);
            var loggingConfigPath = Path.Combine(loggingRoot, "config.json");
            File.WriteAllText(loggingConfigPath, JsonSerializer.Serialize(new
            {
                模型目录 = modelDir,
                模型 = new Dictionary<string, object>
                {
                    ["selftest.gguf"] = new { 环境变量 = new Dictionary<string, string> { ["LEGACY"] = "old" } },
                },
                日志 = new LoggingConfig
                {
                    Engine = new EngineLoggingConfig { Enabled = true },
                    Software = new SoftwareLoggingConfig { Enabled = true },
                    Crash = new CrashLoggingConfig { Enabled = true },
                },
            }));
            var loggingConfigBefore = File.ReadAllBytes(loggingConfigPath);
            var loggingRuntimePath = Path.Combine(loggingRoot, "runtime-overrides.json");
            File.WriteAllText(loggingRuntimePath, JsonSerializer.Serialize(new
            {
                日志 = new LoggingConfig
                {
                    Engine = new EngineLoggingConfig { Enabled = false },
                    Software = new SoftwareLoggingConfig { Enabled = true },
                    Crash = new CrashLoggingConfig { Enabled = false },
                },
            }));

            var loggingSvc = new ConfigService(loggingRoot, loggingRoot);
            var configLogging = loggingSvc.GetLoggingSettings();
            Check(!configLogging.Engine.Enabled && configLogging.Software.Enabled && !configLogging.Crash.Enabled,
                  "runtime logging overrides config and logging-only root is compatible");
            Check(loggingSvc.ReadModelEnv(modelPath).Environment.TryGetValue("LEGACY", out var loggingLegacy) &&
                  loggingLegacy == "old", "logging-only override keeps legacy model fallback");
            var loggingApplyCandidate = loggingSvc.LoadSnapshot();
            Check(loggingSvc.ApplySnapshot(loggingApplyCandidate).Applied, "logging snapshot apply");
            loggingApplyCandidate.Config.Logging.Engine.Enabled = true;
            Check(!loggingSvc.Current.Logging.Engine.Enabled,
                  "applied logging snapshot is isolated from caller mutation");
            var loggingClone = loggingSvc.GetLoggingSettings();
            loggingClone.Engine.Enabled = true;
            Check(!loggingSvc.GetLoggingSettings().Engine.Enabled, "logging getter returns clone");

            var loggingEvents = 0;
            loggingSvc.LoggingSettingsChanged += () => loggingEvents++;
            Check(loggingSvc.SaveLoggingSettings(new LoggingConfig
            {
                Engine = new EngineLoggingConfig { Enabled = true },
                Software = new SoftwareLoggingConfig { Enabled = false },
                Crash = new CrashLoggingConfig { Enabled = true },
                Folder = " custom-logs ",
            }, out var loggingSaveError) && loggingSaveError == null, "logging settings save");
            Check(loggingEvents == 1 && loggingSvc.Current.Logging.Engine.Enabled &&
                  !loggingSvc.Current.Logging.Software.Enabled && loggingSvc.Current.Logging.Crash.Enabled &&
                  loggingSvc.Current.Logging.Folder == "custom-logs",
                  "logging save updates current and raises event");
            loggingSvc.Reload();
            Check(loggingSvc.Current.Logging.Engine.Enabled && !loggingSvc.Current.Logging.Software.Enabled &&
                  loggingSvc.Current.Logging.Crash.Enabled && loggingSvc.Current.Logging.Folder == "custom-logs",
                  "logging settings survive reload");
            Check(File.ReadAllBytes(loggingConfigPath).SequenceEqual(loggingConfigBefore),
                  "config unchanged after logging save");

            var loggingDocument = JsonNode.Parse(File.ReadAllText(loggingRuntimePath))!.AsObject();
            loggingDocument["未知节点"] = JsonNode.Parse("{\"keep\":123}");
            File.WriteAllText(loggingRuntimePath, loggingDocument.ToJsonString());
            Check(loggingSvc.SaveModelEnv(modelPath,
                new Dictionary<string, string> { ["NEW"] = "1" }).Success, "model save with logging node");
            Check(loggingSvc.SaveDirectoryOverrides(new DirectoryOverrides { ModelDir = altModelDir }, out _),
                  "directory save with logging node");
            loggingDocument = JsonNode.Parse(File.ReadAllText(loggingRuntimePath))!.AsObject();
            Check(loggingDocument["日志"] is JsonObject && loggingDocument["未知节点"] is JsonObject,
                  "model/directory saves preserve logging and unknown nodes");

            var unknownOnlyRoot = Path.Combine(root, "logging-unknown-only");
            Directory.CreateDirectory(unknownOnlyRoot);
            File.WriteAllText(Path.Combine(unknownOnlyRoot, "config.json"),
                JsonSerializer.Serialize(new { 模型目录 = modelDir }));
            var unknownOnlyRuntimePath = Path.Combine(unknownOnlyRoot, "runtime-overrides.json");
            File.WriteAllText(unknownOnlyRuntimePath, "{\"扩展节点\":{\"keep\":123}}");
            var unknownOnlySvc = new ConfigService(unknownOnlyRoot, unknownOnlyRoot);
            Check(unknownOnlySvc.SaveDirectoryOverrides(new DirectoryOverrides { ModelDir = altModelDir }, out _),
                  "directory save with unknown-only root");
            var unknownOnlyDocument = JsonNode.Parse(File.ReadAllText(unknownOnlyRuntimePath))!.AsObject();
            Check(unknownOnlyDocument["扩展节点"] is JsonObject,
                  "unknown-only root is preserved rather than treated as legacy models");

            File.WriteAllText(loggingRuntimePath, JsonSerializer.Serialize(new
            {
                模型 = new Dictionary<string, object>
                {
                    ["selftest.gguf"] = new { 环境变量 = new Dictionary<string, string> { ["RUNTIME"] = "yes" } },
                },
                目录 = new DirectoryOverrides { ModelDir = altModelDir },
                日志 = new { 引擎 = new { 启用 = "not-a-bool" } },
            }));
            var brokenLoggingSvc = new ConfigService(loggingRoot, loggingRoot);
            Check(brokenLoggingSvc.ReadModelEnv(altModelPath).Environment.TryGetValue("RUNTIME", out var runtimeOnly) &&
                  runtimeOnly == "yes", "bad logging node does not break model overrides");
            Check(brokenLoggingSvc.Current.ModelDir == altModelDir,
                  "bad logging node does not break directory overrides");
            Check(brokenLoggingSvc.Current.Logging.Engine.Enabled,
                  "bad logging override falls back to config");
            Check(brokenLoggingSvc.LoadSnapshot().Diagnostics.Any(d => d.Message.Contains("「日志」节点解析失败")),
                  "bad logging override reported");
            Check(brokenLoggingSvc.SaveLoggingSettings(new LoggingConfig
            {
                Engine = new EngineLoggingConfig { Enabled = false },
                Software = new SoftwareLoggingConfig { Enabled = true },
                Crash = new CrashLoggingConfig { Enabled = false },
            }, out _), "valid logging save replaces malformed logging node");
            brokenLoggingSvc.Reload();
            Check(!brokenLoggingSvc.Current.Logging.Engine.Enabled && brokenLoggingSvc.Current.Logging.Software.Enabled &&
                  brokenLoggingSvc.ReadModelEnv(altModelPath).Environment.ContainsKey("RUNTIME") &&
                  brokenLoggingSvc.Current.ModelDir == altModelDir,
                  "logging repair preserves model and directory overrides");

            var beforeFailedLoggingSave = brokenLoggingSvc.GetLoggingSettings();
            File.WriteAllText(loggingRuntimePath, broken);
            Check(!brokenLoggingSvc.SaveLoggingSettings(new LoggingConfig
            {
                Engine = new EngineLoggingConfig { Enabled = true },
            }, out var failedLoggingError) && !string.IsNullOrEmpty(failedLoggingError),
                  "malformed runtime file refuses logging overwrite");
            Check(!beforeFailedLoggingSave.Engine.Enabled && !brokenLoggingSvc.Current.Logging.Engine.Enabled &&
                  brokenLoggingSvc.ReadModelEnv(altModelPath).Environment.ContainsKey("RUNTIME"),
                  "failed logging save keeps current settings and model overrides");
            Check(File.ReadAllText(loggingRuntimePath) == broken, "malformed runtime file preserved after logging failure");
            Check(File.ReadAllBytes(loggingConfigPath).SequenceEqual(loggingConfigBefore),
                  "config unchanged after logging failure");

        // 状态目录迁移：非破坏复制四类状态 + logs/，迁移失败回退旧位置并出诊断。
        var legacyRoot = Path.Combine(root, "legacy-app");
        var stateRoot = Path.Combine(root, "state-new");
        Directory.CreateDirectory(Path.Combine(legacyRoot, "logs", "engine"));
        File.WriteAllText(Path.Combine(legacyRoot, "ui-state.json"), "{\"引擎\":\"legacy\"}");
        File.WriteAllText(Path.Combine(legacyRoot, "runtime-overrides.json"), "{}");
        File.WriteAllText(Path.Combine(legacyRoot, "runtime-overrides.json.bak"), "{}");
        File.WriteAllText(Path.Combine(legacyRoot, "runtime-overrides.json.lock"), "lock");
        File.WriteAllText(Path.Combine(legacyRoot, "bench-history.csv"), "h");
        File.WriteAllText(Path.Combine(legacyRoot, "logs", "engine", "old.log"), "old");
        var legacyConfigPath = Path.Combine(legacyRoot, "config.json");
        File.WriteAllText(legacyConfigPath, JsonSerializer.Serialize(new { 模型目录 = modelDir }));
        var migrated = new ConfigService(legacyRoot, stateRoot);
        Check(migrated.StateRoot == stateRoot, "state root switched after migration");
        Check(File.Exists(Path.Combine(legacyRoot, "ui-state.json")) &&
              File.Exists(Path.Combine(legacyRoot, "logs", "engine", "old.log")),
              "migration keeps legacy files");
        Check(File.ReadAllText(Path.Combine(stateRoot, "ui-state.json")).Contains("legacy") &&
              File.Exists(Path.Combine(stateRoot, "runtime-overrides.json.bak")) &&
              File.Exists(Path.Combine(stateRoot, "runtime-overrides.json.lock")) &&
              File.ReadAllText(Path.Combine(stateRoot, "bench-history.csv")) == "h" &&
              File.ReadAllText(Path.Combine(stateRoot, "logs", "engine", "old.log")) == "old",
              "migration copies all four state groups");
        Check(migrated.LoadSnapshot().Diagnostics.Count == 0, "successful migration has no warning");
        Check(migrated.StateRoot == stateRoot && !File.Exists(Path.Combine(stateRoot, "logs", "software")),
              "no eager logs/software directory");

        // 目标落在非法路径：不删旧文件、回退旧位置、诊断写明旧路径。
        var badTarget = Path.Combine(root, "bad|target");
        var failed = new ConfigService(legacyRoot, badTarget);
        Check(failed.StateRoot == legacyRoot, "failed migration falls back to legacy root");
        Check(File.ReadAllText(Path.Combine(legacyRoot, "ui-state.json")).Contains("legacy"),
              "failed migration preserves legacy state");
        Check(failed.LoadSnapshot().Diagnostics.Any(d =>
                  d.Message.Contains("状态目录迁移失败") && d.Message.Contains(legacyRoot)),
              "failed migration reports actionable diagnostic");

        // 电量积分（EnergyMeter）：瓦 × 小时 = Wh，进程级累计、不持久化。
        var meter = new EnergyMeter();
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
        meter.Sample(200, 100, t0);   // 首帧只定基线，不累加
        for (var i = 1; i <= 360; i++) meter.Sample(200, 100, t0.AddSeconds(10 * i));
        Check(Math.Abs(meter.GpuWh - 200) < 0.001 && Math.Abs(meter.CpuWh - 100) < 0.001,
            "energy: 200 W GPU + 100 W CPU for one hour");
        for (var i = 1; i <= 6; i++) meter.Sample(200, null, t0.AddSeconds(3600 + 10 * i));
        Check(Math.Abs(meter.GpuWh - (200 + 200 / 60.0)) < 0.001 && Math.Abs(meter.CpuWh - 100) < 0.001,
            "energy: cpu without reading is not counted");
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
