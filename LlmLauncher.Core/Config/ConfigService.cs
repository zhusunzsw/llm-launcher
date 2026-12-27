using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace LlmLauncher.Core;

/// <summary>config.json 的强类型映射。</summary>
public sealed class Config
{
    [JsonPropertyName("引擎目录")] public string EngineDir { get; set; } = string.Empty;
    [JsonPropertyName("模型目录")] public string ModelDir { get; set; } = string.Empty;
    [JsonPropertyName("模板目录")] public string TemplateDir { get; set; } = string.Empty;
    [JsonPropertyName("引擎")]     public Dictionary<string, EngineConfig> Engines { get; set; } = new();
    [JsonPropertyName("模型")]     public Dictionary<string, ModelConfig>  Models  { get; set; } = new();
    /// <summary>按模型相对路径索引的结构化参数档；null = 尚未首启导入（不回退读 .txt）。</summary>
    [JsonPropertyName("参数档")]   public Dictionary<string, ModelParamProfiles>? ParamProfiles { get; set; }
    [JsonPropertyName("测速")]     public BenchmarkConfig Benchmark { get; set; } = new();
    [JsonPropertyName("日志")]     public LoggingConfig Logging { get; set; } = new();
}

public sealed class ModelConfig
{
    [JsonPropertyName("环境变量")] public Dictionary<string, string> EnvVars { get; set; } = new();
}

/// <summary>一个模型下的参数档集合；键 "默认" 是默认档，其余为具名档（避免空属性名）。</summary>
public sealed class ModelParamProfiles
{
    [JsonPropertyName("档")] public Dictionary<string, ParamProfile> Tiers { get; set; } = new();
}

/// <summary>结构化参数档：只存规范化后的 token 与来源描述，运行时不读 .txt。</summary>
public sealed class ParamProfile
{
    [JsonPropertyName("参数")] public List<string> Args { get; set; } = new();
    [JsonPropertyName("来源")] public string Source { get; set; } = string.Empty;
    /// <summary>编辑器草稿行（含禁用行与注释行）；运行时只用 Args，此字段仅为保真回显。</summary>
    [JsonPropertyName("行")] public List<ParamEditorLine>? Lines { get; set; }
}

public sealed class ParamEditorLine
{
    [JsonPropertyName("文本")] public string Text { get; set; } = string.Empty;
    [JsonPropertyName("启用")] public bool Enabled { get; set; } = true;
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
    /// <summary>模板占位条目：仅作字段示例，不参与引擎发现、首启向导判定与格式冲突检查。</summary>
    [JsonPropertyName("占位")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Placeholder { get; set; }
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

/// <summary>唯一可写事实源 %LOCALAPPDATA%\LlmLauncher\config.json 的加载、首启生成与写回；
/// 历史 runtime-overrides.json 降为只读兼容兜底。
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
    private readonly string? _configGenerationError;

    private static readonly JsonSerializerOptions Options = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,  // 允许 config.json 写 // 注释
        AllowTrailingCommas = true,
    };
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    private static readonly JsonDocumentOptions ReadDocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };
    private static readonly string DefaultTemplate = LoadDefaultTemplate();

    /// <summary>程序目录（相对路径基准；开发态含旧 config.json，发布态为 exe 目录）。</summary>
    public string AppRoot { get; }

    /// <summary>程序自生状态的生效根目录；迁移失败时回退到 AppRoot（旧位置）。</summary>
    public string StateRoot { get; }

    /// <summary>读取结果（读失败时是空配置 + Warnings，不抛异常）</summary>
    public Config Current { get; private set; } = new();

    /// <summary>唯一可写配置载体，与状态目录同根。</summary>
    public string ConfigPath => Path.Combine(StateRoot, "config.json");

    /// <summary>历史运行覆盖；只读兼容，不再由程序写入（用户点「恢复配置值」时仅清「目录」节点）。</summary>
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
        _configGenerationError = EnsureConfig();
        Reload();
    }

    /// <summary>定位程序目录：从 exe 目录逐级向上找旧配置（开发态 exe 在 bin/ 下），
    /// 都没找到则回退 startDir（发布态）。配置载体本身由 StateRoot 决定。</summary>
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

    /// <summary>从当前唯一 config.json 导出只读引擎表与参数档示例到 StateRoot/export；失败仅返回原因，不影响运行。</summary>
    public string? ExportSnapshot()
    {
        try
        {
            lock (_gate) ConfigExport.Export(Current, ConfigExport.DirectoryFor(StateRoot));
            return null;
        }
        catch (Exception ex)
        {
            return $"导出快照失败：{ex.Message}";
        }
    }

    /// <summary>Reads config without publishing it; runtime overrides reload only at apply time.</summary>
    public ConfigLoadSnapshot LoadSnapshot()
    {
        lock (_gate)
        {
            var diagnostics = new List<CatalogDiagnostic>();
            if (_migrationWarning is not null)
                diagnostics.Add(new CatalogDiagnostic(CatalogDiagnosticKind.Config, _migrationWarning));
            if (_configGenerationError is not null)
                diagnostics.Add(new CatalogDiagnostic(CatalogDiagnosticKind.Config, _configGenerationError));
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
                ParamProfiles = config.ParamProfiles,
                Benchmark = config.Benchmark,
                Logging = config.Logging?.Clone() ?? new LoggingConfig(),
            };
            _directoryOverrides = snapshot.RuntimeOverrides?.Directories?.Clone() ?? new DirectoryOverrides();
            return new ConfigApplyResult(true, diagnostic);
        }
    }

    /// <summary>历史运行覆盖中的「目录」节点（仅用于提示「恢复配置值」按钮，全空 = 无旧覆盖）。</summary>
    public DirectoryOverrides GetDirectoryOverrides()
    {
        lock (_gate) return _directoryOverrides.Clone();
    }

    /// <summary>写唯一载体 config.json 的两个目录键（空值 = 删除该键）；随后刷新生效。</summary>
    public bool SaveDirectoryOverrides(DirectoryOverrides directories, out string? error)
    {
        lock (_gate)
        {
            error = null;
            try
            {
                if (!MutateConfig(root =>
                {
                    if (directories.EngineDir != null) SetStringKey(root, "引擎目录", directories.EngineDir);
                    if (directories.ModelDir != null) SetStringKey(root, "模型目录", directories.ModelDir);
                }, out error)) return false;
                return CommitLoadedSnapshot(out error);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    /// <summary>写唯一载体 config.json 的可选「模板目录」键（空串 = 清空）；随后刷新生效。</summary>
    public bool SaveTemplateDir(string templateDir, out string? error)
    {
        lock (_gate)
        {
            error = null;
            try
            {
                if (!MutateConfig(root => SetStringKey(root, "模板目录", templateDir ?? string.Empty), out error)) return false;
                return CommitLoadedSnapshot(out error);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    /// <summary>用户点「恢复配置值」时清除历史运行覆盖的「目录」节点，config.json 不变。</summary>
    public bool ClearLegacyDirectoryOverride(out string? error)
    {
        lock (_gate)
        {
            if (!_runtimeOverrides.ClearLegacyDirectories(out error)) return false;
            Reload();
            return true;
        }
    }

    /// <summary>归一化并保存日志设置到唯一载体 config.json。</summary>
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
            if (!MutateConfig(root => root["日志"] = JsonSerializer.SerializeToNode(normalized, WriteOptions), out error))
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

    /// <summary>把引擎条目写入唯一载体 config.json 并刷新生效；重复键覆盖，但不改其它键。</summary>
    public bool SaveEngine(string key, EngineConfig engine, out string? error)
    {
        lock (_gate)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(key) || engine is null)
            {
                error = "引擎键与条目不能为空";
                return false;
            }
            try
            {
                if (!MutateConfig(root =>
                {
                    var engines = root["引擎"] as JsonObject ?? new JsonObject();
                    engines[key.Trim()] = JsonSerializer.SerializeToNode(engine, WriteOptions);
                    root["引擎"] = engines;
                }, out error)) return false;
                return CommitLoadedSnapshot(out error);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    /// <summary>从唯一载体 config.json 删除一个引擎条目；模型文件与参数档不动。</summary>
    public bool DeleteEngine(string key, out string? error)
    {
        lock (_gate)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(key)) { error = "引擎键不能为空"; return false; }
            try
            {
                var removed = false;
                if (!MutateConfig(root =>
                {
                    if (root["引擎"] is JsonObject engines)
                        removed = engines.Remove(key.Trim());
                }, out error)) return false;
                if (!removed) { error = "找不到要删除的引擎：" + key; return false; }
                return CommitLoadedSnapshot(out error);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    /// <summary>取某模型的结构化档；tierTag 为 null 或 "" 表示默认档。档不存在时返回 null（用引擎默认参数）。</summary>
    public ParamProfile? GetParamProfile(string modelDir, string modelPath, string? tierTag)
    {
        lock (_gate)
        {
            var key = ModelKey(modelDir, modelPath);
            if (Current.ParamProfiles is null ||
                !Current.ParamProfiles.TryGetValue(key, out var model) ||
                model.Tiers is null) return null;
            var tag = string.IsNullOrEmpty(tierTag) ? "默认" : tierTag;
            return model.Tiers.TryGetValue(tag, out var profile) ? profile : null;
        }
    }

    /// <summary>整体替换 config.json 的「参数档」节点并刷新生效（首启导入与「重新导入 .txt」共用）。</summary>
    public bool SaveParamProfiles(IReadOnlyDictionary<string, ModelParamProfiles> profiles, out string? error)
    {
        lock (_gate)
        {
            error = null;
            try
            {
                if (!MutateConfig(root => root["参数档"] = JsonSerializer.SerializeToNode(profiles, WriteOptions), out error)) return false;
                return CommitLoadedSnapshot(out error);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    /// <summary>只原子替换某一个模型某一档的参数与编辑器行，不动 config.json 的其他节点。</summary>
    public bool SaveParamProfile(string modelKey, string tierTag, IReadOnlyList<string> args,
                                 IReadOnlyList<ParamEditorLine>? lines, string source, out string? error)
    {
        lock (_gate)
        {
            error = null;
            try
            {
                if (!MutateConfig(root =>
                {
                    if (root["参数档"] is not JsonObject profiles)
                    {
                        profiles = new JsonObject();
                        root["参数档"] = profiles;
                    }
                    if (profiles[modelKey] is not JsonObject modelNode)
                    {
                        modelNode = new JsonObject();
                        profiles[modelKey] = modelNode;
                    }
                    if (modelNode["档"] is not JsonObject tiers)
                    {
                        tiers = new JsonObject();
                        modelNode["档"] = tiers;
                    }
                    var tag = string.IsNullOrWhiteSpace(tierTag) ? "默认" : tierTag;
                    var profile = new JsonObject
                    {
                        ["参数"] = JsonSerializer.SerializeToNode(args, WriteOptions),
                        ["来源"] = source,
                    };
                    if (lines is not null)
                        profile["行"] = JsonSerializer.SerializeToNode(lines, WriteOptions);
                    tiers[tag] = profile;
                }, out error)) return false;
                return CommitLoadedSnapshot(out error);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    private Config Load(List<CatalogDiagnostic> diagnostics, RuntimeOverrideSnapshot? runtimeOverrides)
    {
        if (!File.Exists(ConfigPath))
        {
            diagnostics.Add(new CatalogDiagnostic(
                CatalogDiagnosticKind.Config, $"未找到配置文件：{ConfigPath}", ConfigPath));
            var empty = new Config { ParamProfiles = new() }; // 缺配置或损坏时不触发首启导入
            ApplyLegacyLoggingFallback(empty, runtimeOverrides, diagnostics);
            return empty;
        }

        Config cfg;
        var hasLoggingNode = false;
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
            hasLoggingNode = loggingNode != null;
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
            var empty = new Config { ParamProfiles = new() }; // 缺配置或损坏时不触发首启导入
            ApplyLegacyLoggingFallback(empty, runtimeOverrides, diagnostics);
            return empty;
        }

        try
        {
            NormalizeConfig(cfg, diagnostics);
            ApplyLegacyDirectoryFallback(cfg, runtimeOverrides?.Directories, diagnostics);
            if (!hasLoggingNode)
                ApplyLegacyLoggingFallback(cfg, runtimeOverrides, diagnostics);
        }
        catch (Exception ex)
        {
            diagnostics.Add(new CatalogDiagnostic(
                CatalogDiagnosticKind.Config, $"config.json 归一化失败（已按空配置继续）：{ex.Message}", ConfigPath));
            var empty = new Config { ParamProfiles = new() }; // 缺配置或损坏时不触发首启导入
            ApplyLegacyLoggingFallback(empty, runtimeOverrides, diagnostics);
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

        if (cfg.ParamProfiles is not null)
        {
            foreach (var kv in cfg.ParamProfiles)
            {
                if (kv.Value == null) continue;
                kv.Value.Tiers ??= new();
                foreach (var tier in kv.Value.Tiers)
                {
                    if (tier.Value == null) continue;
                    tier.Value.Args ??= new();
                    tier.Value.Source ??= string.Empty;
                    if (tier.Value.Lines is not null)
                        foreach (var line in tier.Value.Lines)
                            if (line is not null) { line.Text ??= string.Empty; }
                }
            }
        }

        cfg.Benchmark ??= new();                         // {"测速":null} 不崩（属性初始化器挡不住显式 null）
        cfg.Logging ??= new LoggingConfig();             // {"日志":null} 不崩
        NormalizeLogging(cfg.Logging, diagnostics, "config.json 的「日志」");
    }

    /// <summary>旧 runtime-overrides.json 的「日志」仅在 config.json 缺该节点时兜底；否则配置为准。</summary>
    private static void ApplyLegacyLoggingFallback(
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

    /// <summary>旧 runtime-overrides.json 的「目录」仅在 config.json 对应键为空时兜底；
    /// 覆盖路径不存在/无效时出一条诊断并留空。</summary>
    private void ApplyLegacyDirectoryFallback(
        Config cfg, DirectoryOverrides? overrides, List<CatalogDiagnostic> diagnostics)
    {
        if (overrides == null || overrides.IsEmpty) return;
        if (cfg.EngineDir.Length == 0)
            ApplyDirectoryOverride("引擎目录", overrides.EngineDir, v => cfg.EngineDir = v, diagnostics);
        if (cfg.ModelDir.Length == 0)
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
                $"旧运行覆盖里的「{label}」不存在（已留空）：{resolved}"));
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

    /// <summary>读某模型配置的环境变量：唯一载体 config.json 优先（空对象也优先），
    /// 未配置时才只读兼容历史 runtime-overrides.json；都没有 → 空字典。</summary>
    public ModelEnvReadResult ReadModelEnv(string modelPath)
    {
        lock (_gate)
        {
            try
            {
                var cfg = Current;
                var key = ModelKey(cfg.ModelDir, modelPath);
                if (cfg.Models.TryGetValue(key, out var mc) &&
                    mc?.EnvVars is { Count: > 0 })
                    return new ModelEnvReadResult(mc.EnvVars, Array.Empty<CatalogDiagnostic>());
                if (cfg.Models.ContainsKey(key))
                    return new ModelEnvReadResult(EmptyEnv, Array.Empty<CatalogDiagnostic>());
                if (_runtimeOverrides.TryGetModelEnv(key, out var legacyEnv))
                    return new ModelEnvReadResult(legacyEnv, Array.Empty<CatalogDiagnostic>());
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

    /// <summary>把模型环境变量原子写入唯一载体 config.json 的「模型」节点；
    /// env 为空 → 保留空环境变量节点，用来屏蔽历史运行覆盖中的同名键。</summary>
    public ModelEnvSaveResult SaveModelEnv(string modelPath, IReadOnlyDictionary<string, string> env)
    {
        lock (_gate)
        {
            try
            {
                var cfg = Current;
                var key = ModelKey(cfg.ModelDir, modelPath);
                var hasLegacyOverride = _runtimeOverrides.TryGetModelEnv(key, out var legacyEnv) &&
                                        legacyEnv.Count > 0;

                if (!MutateConfig(root =>
                {
                    var models = root["模型"] as JsonObject ?? new JsonObject();
                    var model = models[key] as JsonObject ?? new JsonObject();
                    model["环境变量"] = JsonSerializer.SerializeToNode(
                        env.Where(kv => !string.IsNullOrWhiteSpace(kv.Key))
                           .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                           .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
                        WriteOptions);
                    models[key] = model;
                    root["模型"] = models;
                }, out var error))
                    return new ModelEnvSaveResult(
                        false,
                        new[] { new CatalogDiagnostic(CatalogDiagnosticKind.Config, $"config.json 写入失败：{error}") });
                if (!CommitLoadedSnapshot(out var applyError))
                    return new ModelEnvSaveResult(
                        false,
                        new[] { new CatalogDiagnostic(CatalogDiagnosticKind.Config, $"配置刷新失败：{applyError}") });

                CatalogDiagnostic? migration = null;
                if (!_legacyMigrationNoticeAdded && hasLegacyOverride)
                {
                    migration = new CatalogDiagnostic(
                        CatalogDiagnosticKind.Config,
                        "旧运行覆盖中的环境变量已合拢进 config.json；runtime-overrides.json 保留只读兼容，"
                        + "今后不再更新。");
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
                            $"config.json 写入失败：{ex.Message}"),
                    });
            }
        }
    }

    private static string LoadDefaultTemplate()
    {
        using var stream = typeof(ConfigService).Assembly.GetManifestResourceStream("LlmLauncher.Core.DefaultConfig.json");
        if (stream is null) return "{}";
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>首启非破坏生成唯一载体：内置脱敏模板 + 旧 AppRoot config.json + 历史运行覆盖节点。</summary>
    private string? EnsureConfig()
    {
        try
        {
            if (File.Exists(ConfigPath)) return null;
            var root = ParseConfigJson(DefaultTemplate);
            var legacyConfigPath = Path.Combine(AppRoot, "config.json");
            var legacyHadLogging = false;
            if (!SamePath(legacyConfigPath, ConfigPath) && File.Exists(legacyConfigPath))
            {
                var legacyRoot = ParseConfigJson(File.ReadAllText(legacyConfigPath));
                legacyHadLogging = legacyRoot.ContainsKey("日志");
                OverlayReplace(root, legacyRoot);
            }
            MergeLegacyOverrides(root, legacyHadLogging);
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            using var processLock = AtomicJson.AcquireLock(ConfigPath + ".lock");
            if (!File.Exists(ConfigPath))
                AtomicJson.WriteAtomically(ConfigPath, root.ToJsonString(WriteOptions));
            return null;
        }
        catch (Exception ex)
        {
            return $"首次配置生成失败（已按内置默认继续运行，旧文件保留在 {AppRoot}）：{ex.Message}";
        }
    }

    /// <summary>合拢历史「模型 / 目录 / 日志」节点：已合拢的配置为准，旧节点仅补缺失。</summary>
    private void MergeLegacyOverrides(JsonObject root, bool legacyHadLogging)
    {
        var snapshot = _runtimeOverrides.LoadSnapshot();
        var compat = new JsonObject();
        if (snapshot.Models.Count > 0)
        {
            var models = new JsonObject();
            foreach (var (key, env) in snapshot.Models)
                models[key] = new JsonObject { ["环境变量"] = JsonSerializer.SerializeToNode(env, WriteOptions) };
            compat["模型"] = models;
        }
        if (snapshot.Logging != null)
            compat["日志"] = JsonSerializer.SerializeToNode(snapshot.Logging, WriteOptions);
        OverlayMissing(root, compat);
        // 用户历史日志覆盖优先于内置默认；旧 config.json 自带「日志」时仍以旧配置为准。
        if (!legacyHadLogging && compat["日志"] is { } logging)
            root["日志"] = logging.DeepClone();

        if (snapshot.Directories is { IsEmpty: false } dirs)
        {
            if (string.IsNullOrWhiteSpace(FirstString(root, "引擎目录")) && !string.IsNullOrWhiteSpace(dirs.EngineDir))
                root["引擎目录"] = dirs.EngineDir.Trim();
            if (string.IsNullOrWhiteSpace(FirstString(root, "模型目录")) && !string.IsNullOrWhiteSpace(dirs.ModelDir))
                root["模型目录"] = dirs.ModelDir.Trim();
        }
    }

    private static string FirstString(JsonObject root, string key) =>
        root[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : string.Empty;

    private static void SetStringKey(JsonObject root, string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) root.Remove(key);
        else root[key] = value.Trim();
    }

    private static void OverlayReplace(JsonObject target, JsonObject source)
    {
        foreach (var (key, value) in source)
            target[key] = value?.DeepClone();
    }

    private static void OverlayMissing(JsonObject target, JsonObject source)
    {
        foreach (var (key, value) in source)
        {
            if (!target.ContainsKey(key) || target[key] is null)
                target[key] = value?.DeepClone();
            else if (target[key] is JsonObject nested && value is JsonObject nestedSource)
                OverlayMissing(nested, nestedSource);
        }
    }

    private static JsonObject ParseConfigJson(string json) =>
        JsonNode.Parse(json, documentOptions: ReadDocumentOptions) as JsonObject
        ?? throw new InvalidDataException("config.json 根节点不是 JSON 对象");

    private JsonObject ReadConfigRoot() =>
        File.Exists(ConfigPath) ? ParseConfigJson(File.ReadAllText(ConfigPath)) : new JsonObject();

    /// <summary>跨进程锁覆盖「读根→修改→原子写」全过程，避免两个保存者互相覆盖对方节点。</summary>
    private bool MutateConfig(Action<JsonObject> mutate, out string? error)
    {
        error = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            using var processLock = AtomicJson.AcquireLock(ConfigPath + ".lock");
            var root = ReadConfigRoot();
            mutate(root);
            AtomicJson.WriteAtomically(ConfigPath, root.ToJsonString(WriteOptions));
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>写入成功后重读并提交到 Current；候选运行覆盖失效时返回 false，不能假装保存成功。</summary>
    private bool CommitLoadedSnapshot(out string? error)
    {
        error = null;
        var result = ApplySnapshot(LoadSnapshot());
        if (result.Applied) return true;
        error = result.Diagnostic?.Message ?? "配置刷新失败";
        return false;
    }

    private static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>自动门禁校对（纯计算，不读取也不写入真实状态目录）：内置默认模板与仓库文件逐字一致、
    /// 模板字段递归 ⊆ 强类型 schema、模板无本机路径/密钥。导出快照往返由 selftest 在隔离临时目录验证。</summary>
    internal static string? VerifyTemplateAndExport()
    {
        var templatePath = FindFileUp(AppContext.BaseDirectory, Path.Combine("LlmLauncher.App", "config.json.example"));
        if (templatePath is null) return "找不到仓库模板 LlmLauncher.App/config.json.example";
        if (!string.Equals(File.ReadAllText(templatePath).Replace("\r\n", "\n"), DefaultTemplate.Replace("\r\n", "\n"), StringComparison.Ordinal))
            return "内置默认模板与 LlmLauncher.App/config.json.example 不一致";

        var root = ParseConfigJson(DefaultTemplate);
        if (ValidateTemplateSchema(root) is { } schemaError) return schemaError;
        if (FindLocalPathOrSecret(DefaultTemplate) is { } sensitive)
            return "内置默认模板含本机路径或密钥：" + sensitive;
        return null;
    }

    /// <summary>模板中出现的每个字段都必须落在强类型 JSON schema 内（递归检查对象节点）。</summary>
    private static string? ValidateTemplateSchema(JsonObject root)
    {
        if (CheckTemplateKeys(root, "顶层", PropertyNames<Config>()) is { } top) return top;

        if (root.TryGetPropertyValue("引擎", out var enginesNode))
        {
            if (enginesNode is not JsonObject engines) return "内置默认模板「引擎」不是对象";
            foreach (var (name, node) in engines)
            {
                if (node is not JsonObject obj) return $"内置默认模板「引擎.{name}」不是对象";
                if (CheckTemplateKeys(obj, "引擎." + name, PropertyNames<EngineConfig>()) is { } err) return err;
            }
        }
        if (root.TryGetPropertyValue("模型", out var modelsNode))
        {
            if (modelsNode is not JsonObject models) return "内置默认模板「模型」不是对象";
            foreach (var (name, node) in models)
            {
                if (node is not JsonObject obj) return $"内置默认模板「模型.{name}」不是对象";
                if (CheckTemplateKeys(obj, "模型." + name, PropertyNames<ModelConfig>()) is { } err) return err;
            }
        }
        if (root.TryGetPropertyValue("参数档", out var profilesNode))
        {
            if (profilesNode is not JsonObject profiles) return "内置默认模板「参数档」不是对象";
            foreach (var (model, modelNode) in profiles)
            {
                if (modelNode is not JsonObject modelObj) return $"内置默认模板「参数档.{model}」不是对象";
                if (CheckTemplateKeys(modelObj, "参数档." + model, PropertyNames<ModelParamProfiles>()) is { } err) return err;
                if (!modelObj.TryGetPropertyValue("档", out var tiersNode)) continue;
                if (tiersNode is not JsonObject tiers) return $"内置默认模板「参数档.{model}.档」不是对象";
                foreach (var (tier, tierNode) in tiers)
                {
                    var path = $"参数档.{model}.档.{tier}";
                    if (tierNode is not JsonObject tierObj) return $"内置默认模板「{path}」不是对象";
                    if (CheckTemplateKeys(tierObj, path, PropertyNames<ParamProfile>()) is { } tierErr) return tierErr;
                    if (!tierObj.TryGetPropertyValue("行", out var linesNode) || linesNode is null) continue;
                    if (linesNode is not JsonArray lines) return $"内置默认模板「{path}.行」不是数组";
                    foreach (var line in lines)
                    {
                        if (line is not JsonObject lineObj) return $"内置默认模板「{path}.行」元素不是对象";
                        if (CheckTemplateKeys(lineObj, path + ".行[]", PropertyNames<ParamEditorLine>()) is { } lineErr) return lineErr;
                    }
                }
            }
        }
        if (root.TryGetPropertyValue("测速", out var benchmarkNode))
        {
            if (benchmarkNode is not JsonObject benchmark) return "内置默认模板「测速」不是对象";
            if (CheckTemplateKeys(benchmark, "测速", PropertyNames<BenchmarkConfig>()) is { } err) return err;
        }
        if (root.TryGetPropertyValue("日志", out var loggingNode))
        {
            if (loggingNode is not JsonObject logging) return "内置默认模板「日志」不是对象";
            if (CheckTemplateKeys(logging, "日志", PropertyNames<LoggingConfig>()) is { } err) return err;
            if (logging.TryGetPropertyValue("引擎", out var engineNode))
            {
                if (engineNode is not JsonObject engineSection) return "内置默认模板「日志.引擎」不是对象";
                if (CheckTemplateKeys(engineSection, "日志.引擎", PropertyNames<EngineLoggingConfig>()) is { } engineErr) return engineErr;
            }
            if (logging.TryGetPropertyValue("软件", out var softwareNode))
            {
                if (softwareNode is not JsonObject softwareSection) return "内置默认模板「日志.软件」不是对象";
                if (CheckTemplateKeys(softwareSection, "日志.软件", PropertyNames<SoftwareLoggingConfig>()) is { } softwareErr) return softwareErr;
            }
            if (logging.TryGetPropertyValue("崩溃", out var crashNode))
            {
                if (crashNode is not JsonObject crashSection) return "内置默认模板「日志.崩溃」不是对象";
                if (CheckTemplateKeys(crashSection, "日志.崩溃", PropertyNames<CrashLoggingConfig>()) is { } crashErr) return crashErr;
            }
        }
        return null;
    }

    private static string? CheckTemplateKeys(JsonObject obj, string path, HashSet<string> known)
    {
        var unknown = obj.Select(k => k.Key).Where(k => !known.Contains(k)).ToArray();
        return unknown.Length == 0 ? null : $"内置默认模板「{path}」含未知字段：" + string.Join("、", unknown);
    }

    private static string? FindLocalPathOrSecret(string template)
    {
        var localPath = Regex.Match(template, @"(?i)(?<![A-Za-z0-9])[A-Z]:[\\/]");
        if (localPath.Success) return "本机盘符路径 " + localPath.Value;
        var secret = Regex.Match(template,
            @"(?i)(--api-key|api[_-]?key\s*[""']?\s*[:=]|[""']?(password|passwd|secret|token)[""']?\s*[:=]\s*[""'][^""']+[""']|\bbearer\s+[A-Za-z0-9._-]{8,}|\bsk-[A-Za-z0-9_-]{8,})");
        return secret.Success ? "疑似密钥 " + secret.Value : null;
    }

    private static HashSet<string> PropertyNames<T>() => new(
        typeof(T).GetProperties()
            .Select(p => p.GetCustomAttributes(typeof(JsonPropertyNameAttribute), false)
                .OfType<JsonPropertyNameAttribute>().FirstOrDefault()?.Name)
            .Where(n => n is not null).Select(n => n!), StringComparer.Ordinal);

    private static string? FindFileUp(string startDir, string relative)
    {
        for (var dir = new DirectoryInfo(startDir); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, relative);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    internal static void RunSelfTest()
    {
        var realConfig = Path.Combine(StateDirectory.Root, "config.json");
        var realExportDir = ConfigExport.DirectoryFor(StateDirectory.Root);
        var realBefore = FileState(realConfig);
        var realExportBefore = DirectoryState(realExportDir);

        var templateDrift = VerifyTemplateAndExport();
        Check(templateDrift is null, "template/export consistency: " + (templateDrift ?? "ok"));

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
        try
        {
            Directory.CreateDirectory(modelDir);
            File.WriteAllBytes(modelPath, Array.Empty<byte>());

            // 内置默认模板：脱敏、可解析、含通用引擎条目与三个目录键。
            Check(!string.IsNullOrWhiteSpace(DefaultTemplate) && DefaultTemplate.Contains("llama_cpp_CUDA"),
                "embedded default template loaded");
            Check(!DefaultTemplate.Contains("C:\\Local_Llm") && !DefaultTemplate.Contains("1111"),
                "default template sanitized");
            var templateRoot = ParseConfigJson(DefaultTemplate);
            Check(templateRoot["引擎"] is JsonObject { Count: > 0 } &&
                  templateRoot.ContainsKey("日志") && templateRoot.ContainsKey("引擎目录") &&
                  templateRoot.ContainsKey("模型目录") && templateRoot.ContainsKey("模板目录"),
                "default template has usable shape");
            var templateEngine = templateRoot["引擎"]?["llama_cpp_CUDA"] as JsonObject;
            Check(templateEngine?["占位"] is JsonValue placeholderValue &&
                  placeholderValue.TryGetValue<bool>(out var isPlaceholder) && isPlaceholder,
                "default template engine is marked as placeholder");

            // 首启无 config.json：按内置模板在状态目录生成可用默认配置，AppRoot 不落配置文件。
            var freshApp = Path.Combine(root, "fresh-app");
            var freshState = Path.Combine(root, "fresh-state");
            Directory.CreateDirectory(freshApp);
            var fresh = new ConfigService(freshApp, freshState);
            var freshConfig = Path.Combine(freshState, "config.json");
            Check(File.Exists(freshConfig) && !File.Exists(Path.Combine(freshApp, "config.json")),
                "first launch generates config in state root only");
            Check(fresh.Current.Engines.TryGetValue("llama_cpp_CUDA", out var freshEngine) &&
                  freshEngine.Placeholder && fresh.Current.EngineDir.Length == 0,
                "generated config is usable default");
            Check(fresh.LoadSnapshot().Diagnostics.Count == 0, "first launch has no warning");
            Check(!Directory.Exists(Path.Combine(freshState, "logs")), "no eager logs directory");

            // 首启非破坏合拢旧 AppRoot config.json 与 runtime-overrides 的「模型 / 目录 / 日志」节点。
            var legacyApp = Path.Combine(root, "legacy-app");
            var mergedState = Path.Combine(root, "merged-state");
            Directory.CreateDirectory(legacyApp);
            var legacyConfigPath = Path.Combine(legacyApp, "config.json");
            var legacyRuntimePath = Path.Combine(legacyApp, "runtime-overrides.json");
            File.WriteAllText(legacyConfigPath, JsonSerializer.Serialize(new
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
            }));
            var legacyBefore = File.ReadAllBytes(legacyConfigPath);
            File.WriteAllText(legacyRuntimePath, JsonSerializer.Serialize(new
            {
                模型 = new Dictionary<string, object>
                {
                    ["runtime-only.gguf"] = new
                    {
                        环境变量 = new Dictionary<string, string> { ["FROM_RUNTIME"] = "yes" },
                    },
                    ["selftest.gguf"] = new
                    {
                        环境变量 = new Dictionary<string, string> { ["SHOULD_NOT_WIN"] = "1" },
                    },
                },
                目录 = new DirectoryOverrides { EngineDir = modelDir },
                日志 = new LoggingConfig
                {
                    Engine = new EngineLoggingConfig { Enabled = true },
                },
            }));
            var runtimeBefore = File.ReadAllBytes(legacyRuntimePath);
            var merged = new ConfigService(legacyApp, mergedState);
            var mergedConfigPath = Path.Combine(mergedState, "config.json");
            Check(File.Exists(mergedConfigPath) &&
                  File.ReadAllBytes(legacyConfigPath).SequenceEqual(legacyBefore) &&
                  File.ReadAllBytes(legacyRuntimePath).SequenceEqual(runtimeBefore),
                "first launch merges without touching legacy files");
            Check(merged.ConfigPath == mergedConfigPath &&
                  merged.Current.ModelDir == modelDir && merged.Current.EngineDir == modelDir &&
                  merged.Current.Engines.ContainsKey("selftest") && merged.Current.Engines.Count == 1,
                "merged config keeps legacy values and template defaults");
            Check(merged.Current.Logging.Engine.Enabled, "merged config keeps legacy logging");
            Check(merged.ReadModelEnv(modelPath).Environment.TryGetValue("LEGACY", out var old) && old == "old",
                "merged config keeps legacy model env");
            Check(merged.ReadModelEnv(Path.Combine(modelDir, "runtime-only.gguf")).Environment
                    .TryGetValue("FROM_RUNTIME", out var fromRuntime) && fromRuntime == "yes",
                "merged config fills missing model env from runtime overrides");
            Check(!merged.LoadSnapshot().Diagnostics.Any(d => d.Message.Contains("首次配置生成失败")),
                "merge has no failure diagnostic");

            // 唯一可写载体：环境变量 / 目录 / 日志均写回 config.json，旧运行覆盖只读不改。
            Check(merged.SaveModelEnv(modelPath,
                new Dictionary<string, string> { ["NEW"] = "1" }).Success, "config model env save");
            var runtime = merged.ReadModelEnv(modelPath).Environment;
            Check(runtime.TryGetValue("NEW", out var value) && value == "1" && !runtime.ContainsKey("LEGACY"),
                "config model env replaces legacy group");
            Check(File.ReadAllBytes(legacyRuntimePath).SequenceEqual(runtimeBefore),
                "runtime overrides stay byte-identical after config writes");
            Check(File.Exists(mergedConfigPath + ".bak"), "config backup created");
            Check(merged.SaveModelEnv(modelPath, new Dictionary<string, string>()).Success &&
                  merged.ReadModelEnv(modelPath).Environment.Count == 0,
                "empty config env masks legacy group");
            Check(merged.SaveModelEnv(modelPath,
                new Dictionary<string, string> { ["LATEST"] = "yes" }).Success, "latest config env saved");

            var altModelDir = Path.Combine(root, "models-alt");
            Directory.CreateDirectory(altModelDir);
            var altModelPath = Path.Combine(altModelDir, "selftest.gguf");
            File.WriteAllBytes(altModelPath, Array.Empty<byte>());
            Check(merged.SaveDirectoryOverrides(new DirectoryOverrides { ModelDir = altModelDir }, out _),
                "config directory save");
            Check(merged.Current.ModelDir == altModelDir && merged.Current.EngineDir == modelDir,
                "config directory applied");
            var configAfterDir = ParseConfigJson(File.ReadAllText(mergedConfigPath));
            Check(FirstString(configAfterDir, "模型目录") == altModelDir &&
                  FirstString(configAfterDir, "引擎目录") == modelDir,
                "config.json holds both directories");
            Check(merged.SaveDirectoryOverrides(new DirectoryOverrides { EngineDir = "", ModelDir = "" }, out _) &&
                  merged.Current.ModelDir == "",
                "clearing config directory key");
            Check(merged.SaveDirectoryOverrides(new DirectoryOverrides { ModelDir = modelDir }, out _),
                "restore config directory");

            var loggingEvents = 0;
            merged.LoggingSettingsChanged += () => loggingEvents++;
            Check(merged.SaveLoggingSettings(new LoggingConfig
            {
                Engine = new EngineLoggingConfig { Enabled = true },
                Software = new SoftwareLoggingConfig { Enabled = false },
                Crash = new CrashLoggingConfig { Enabled = true },
                Folder = " custom-logs ",
            }, out var loggingSaveError) && loggingSaveError == null, "config logging save");
            Check(loggingEvents == 1 && merged.GetLoggingSettings().Engine.Enabled &&
                  merged.GetLoggingSettings().Folder == "custom-logs", "logging save updates current and raises event");
            merged.Reload();
            Check(merged.Current.Logging.Engine.Enabled && merged.Current.Logging.Crash.Enabled &&
                  merged.Current.Logging.Folder == "custom-logs", "logging settings survive reload");
            Check(File.ReadAllBytes(legacyRuntimePath).SequenceEqual(runtimeBefore),
                "legacy runtime overrides still untouched after logging save");

            // 「恢复配置值」只清旧「目录」覆盖，其余旧节点保留只读兼容。
            Check(merged.GetDirectoryOverrides().EngineDir == modelDir, "legacy directory override visible");
            Check(merged.ClearLegacyDirectoryOverride(out _), "legacy directory override cleared");
            var legacyAfterReset = JsonNode.Parse(File.ReadAllText(merged.RuntimeOverridesPath))!.AsObject();
            Check(!legacyAfterReset.ContainsKey("目录") && legacyAfterReset["模型"] is JsonObject &&
                  legacyAfterReset["日志"] is JsonObject &&
                  File.ReadAllBytes(legacyRuntimePath).SequenceEqual(runtimeBefore),
                "reset keeps legacy model and logging nodes");
            Check(merged.Current.ModelDir == modelDir && merged.Current.Logging.Engine.Enabled,
                "reset keeps config values");

            // 损坏的旧运行覆盖不崩、不阻断 config.json 写入。
            const string broken = "{ broken json";
            File.WriteAllText(merged.RuntimeOverridesPath, broken);
            var corrupt = new ConfigService(legacyApp, mergedState);
            Check(corrupt.LoadSnapshot().Diagnostics.Any(d => d.Message.Contains("runtime-overrides.json 读取/解析失败")),
                "corrupt runtime override reported");
            Check(corrupt.SaveModelEnv(modelPath, new Dictionary<string, string> { ["STILL_WORKS"] = "1" }).Success,
                "config writes still work with corrupt runtime override");
            Check(File.ReadAllText(corrupt.RuntimeOverridesPath) == broken, "corrupt runtime override preserved");

            // 旧运行覆盖仅在 config.json 缺键时兜底；同键以 config 为准。
            var fallbackRoot = Path.Combine(root, "fallback");
            Directory.CreateDirectory(fallbackRoot);
            File.WriteAllText(Path.Combine(fallbackRoot, "config.json"), "{}");
            File.WriteAllText(Path.Combine(fallbackRoot, "runtime-overrides.json"), JsonSerializer.Serialize(new
            {
                目录 = new DirectoryOverrides { ModelDir = modelDir },
                模型 = new Dictionary<string, object>
                {
                    ["selftest.gguf"] = new { 环境变量 = new Dictionary<string, string> { ["FALLBACK"] = "ok" } },
                },
                日志 = new LoggingConfig { Engine = new EngineLoggingConfig { Enabled = true } },
            }));
            var fallbackSvc = new ConfigService(fallbackRoot, fallbackRoot);
            Check(fallbackSvc.Current.ModelDir == modelDir &&
                  fallbackSvc.Current.Logging.Engine.Enabled &&
                  fallbackSvc.ReadModelEnv(modelPath).Environment.TryGetValue("FALLBACK", out var fb) && fb == "ok",
                "legacy runtime overrides fill missing config keys");
            Check(fallbackSvc.SaveDirectoryOverrides(new DirectoryOverrides { ModelDir = altModelDir }, out _) &&
                  fallbackSvc.Current.ModelDir == altModelDir,
                "config directory wins over legacy override");

            // 日志非法值与损坏 config 的诊断仍不崩。
            var defaultLoggingRoot = Path.Combine(root, "logging-default");
            Directory.CreateDirectory(defaultLoggingRoot);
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

            var malformedLoggingRoot = Path.Combine(root, "logging-config-malformed");
            Directory.CreateDirectory(malformedLoggingRoot);
            File.WriteAllText(Path.Combine(malformedLoggingRoot, "config.json"), JsonSerializer.Serialize(new
            {
                模型目录 = modelDir,
                模型 = new Dictionary<string, object>
                {
                    ["selftest.gguf"] = new { 环境变量 = new Dictionary<string, string> { ["KEEP"] = "yes" } },
                },
                日志 = new { 引擎 = new { 启用 = "not-a-bool" } },
            }));
            var malformedSvc = new ConfigService(malformedLoggingRoot, malformedLoggingRoot);
            Check(malformedSvc.Current.ModelDir == modelDir &&
                  malformedSvc.ReadModelEnv(modelPath).Environment.TryGetValue("KEEP", out var keep) &&
                  keep == "yes" && !malformedSvc.Current.Logging.Engine.Enabled &&
                  malformedSvc.LoadSnapshot().Diagnostics.Any(d =>
                      d.Message.Contains("config.json 的「日志」节点解析失败")),
                "bad config logging falls back without breaking models or directories");

            // 状态目录迁移仍保留旧文件，生成的新 config.json 落在状态根。
            var stateLegacy = Path.Combine(root, "state-legacy");
            var stateNew = Path.Combine(root, "state-new");
            Directory.CreateDirectory(Path.Combine(stateLegacy, "logs", "engine"));
            File.WriteAllText(Path.Combine(stateLegacy, "ui-state.json"), "{\"引擎\":\"legacy\"}");
            File.WriteAllText(Path.Combine(stateLegacy, "runtime-overrides.json"), "{}");
            File.WriteAllText(Path.Combine(stateLegacy, "runtime-overrides.json.bak"), "{}");
            File.WriteAllText(Path.Combine(stateLegacy, "runtime-overrides.json.lock"), "lock");
            File.WriteAllText(Path.Combine(stateLegacy, "bench-history.csv"), "h");
            File.WriteAllText(Path.Combine(stateLegacy, "logs", "engine", "old.log"), "old");
            File.WriteAllText(Path.Combine(stateLegacy, "config.json"), JsonSerializer.Serialize(new { 模型目录 = modelDir }));
            var migrated = new ConfigService(stateLegacy, stateNew);
            Check(migrated.StateRoot == stateNew && File.Exists(Path.Combine(stateNew, "config.json")),
                "state migration generates config in state root");
            Check(File.Exists(Path.Combine(stateLegacy, "ui-state.json")) &&
                  File.Exists(Path.Combine(stateLegacy, "logs", "engine", "old.log")),
                "state migration keeps legacy files");
            Check(migrated.LoadSnapshot().Diagnostics.Count == 0, "successful state migration has no warning");

            var badTarget = Path.Combine(root, "bad|target");
            var failed = new ConfigService(stateLegacy, badTarget);
            Check(failed.StateRoot == stateLegacy &&
                  failed.ConfigPath == Path.Combine(stateLegacy, "config.json") &&
                  failed.LoadSnapshot().Diagnostics.Any(d =>
                      d.Message.Contains("状态目录迁移失败") && d.Message.Contains(stateLegacy)),
                "failed state migration falls back to legacy root with diagnostic");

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

            // 引擎条目写入唯一载体并刷新生效，不触碰已有条目。
            var writable = new ConfigService(freshApp, freshState);
            var beforeCount = writable.Current.Engines.Count;
            Check(writable.SaveEngine("probe_engine", new EngineConfig
            {
                Display = "Probe Engine", ModelFormat = "gguf", ExeName = "probe.exe",
                ExePath = Path.Combine(root, "probe.exe"), ModelArgFlag = "-m",
            }, out var saveError) && saveError is null && writable.Current.Engines.Count == beforeCount + 1 &&
                  writable.Current.Engines.ContainsKey("probe_engine"),
                "SaveEngine writes unique config and refreshes Current");
            Check(writable.LoadSnapshot().Config.Engines.ContainsKey("probe_engine") &&
                  writable.Current.Engines.ContainsKey("llama_cpp_CUDA"),
                "SaveEngine keeps existing engines");
            EngineProbe.RunSelfTest();

            // 导出快照往返只在随机临时目录：ConfigService(root, tempState) 导出后 Verify 一致，篡改可检出。
            Check(!SamePath(writable.StateRoot, StateDirectory.Root) && !SamePath(fresh.StateRoot, StateDirectory.Root) &&
                  !SamePath(fresh.StateRoot, freshApp),
                "selftest config services use isolated temp state roots");
            var exportDir = ConfigExport.DirectoryFor(freshState);
            Check(writable.ExportSnapshot() is null && Directory.Exists(exportDir) &&
                  ConfigExport.Verify(writable.Current, exportDir) is null &&
                  File.GetAttributes(Path.Combine(exportDir, "engines.md")).HasFlag(FileAttributes.ReadOnly) &&
                  File.ReadAllText(Path.Combine(exportDir, "engines.md")).Contains("probe_engine"),
                  "ConfigExport writes read-only snapshots matching config");
            var enginesPath = Path.Combine(exportDir, "engines.md");
            File.SetAttributes(enginesPath, FileAttributes.Normal);
            File.AppendAllText(enginesPath, "\n<!-- tampered -->\n");
            Check(ConfigExport.Verify(writable.Current, exportDir) is not null,
                "ConfigExport.Verify detects tampered snapshot in temp export dir");

            // 自检全程不得触碰真实用户状态目录（config.json 与 export 快照保持原样）。
            Check(FileState(realConfig) == realBefore && DirectoryState(realExportDir) == realExportBefore,
                "selftest leaves real user StateDirectory.Root untouched");
        }
        finally
        {
            try
            {
                if (Directory.Exists(root))
                {
                    foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                        File.SetAttributes(file, FileAttributes.Normal);
                    Directory.Delete(root, recursive: true);
                }
            }
            catch { }
        }
    }

    private static string FileState(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? $"{info.Length}:{info.LastWriteTimeUtc.Ticks}" : "absent";
    }

    private static string DirectoryState(string path)
    {
        var dir = new DirectoryInfo(path);
        if (!dir.Exists) return "absent";
        return dir.LastWriteTimeUtc.Ticks + "|" + string.Join(";", dir.GetFiles()
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .Select(f => $"{f.Name}:{f.Length}:{f.LastWriteTimeUtc.Ticks}"));
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("ConfigService selftest failed: " + name);
    }
}
