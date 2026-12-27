using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace LlmLauncher.Core;

/// <summary>历史运行覆盖（runtime-overrides.json）的只读兼容层：
/// 唯一可写事实源已合拢进 %LOCALAPPDATA%\LlmLauncher\config.json，本文件只读作缺失项兜底，
/// 仅在用户明确点「恢复配置值」时清除旧「目录」节点。</summary>
internal sealed class RuntimeOverrideStore
{
    private static readonly IReadOnlyDictionary<string, string> EmptyEnv =
        new Dictionary<string, string>();

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly object _gate = new();
    private Dictionary<string, IReadOnlyDictionary<string, string>> _models =
        new(StringComparer.Ordinal);
    private LoggingConfig? _logging;
    private long _version;

    public string FilePath { get; }

    public RuntimeOverrideStore(string stateRoot)
    {
        FilePath = Path.Combine(stateRoot, "runtime-overrides.json");
    }

    internal RuntimeOverrideSnapshot LoadSnapshot()
    {
        lock (_gate)
        {
            var version = _version;
            try
            {
                var document = ReadDocument(out var fingerprint);
                return new RuntimeOverrideSnapshot(
                    BuildSnapshot(document.Models),
                    document.Directories?.Clone(),
                    document.Logging?.Clone(),
                    document.Warning,
                    version,
                    fingerprint);
            }
            catch (Exception ex)
            {
                return new RuntimeOverrideSnapshot(
                    new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal),
                    null,
                    null,
                    $"runtime-overrides.json 读取/解析失败（已忽略旧运行覆盖，继续使用 config.json）：{ex.Message}",
                    version, AtomicJson.Fingerprint(FilePath));
            }
        }
    }

    internal bool TryApplySnapshot(RuntimeOverrideSnapshot snapshot, out string? warning)
    {
        lock (_gate)
        {
            if (snapshot.Version != _version ||
                !string.Equals(snapshot.Fingerprint, AtomicJson.Fingerprint(FilePath), StringComparison.Ordinal))
            {
                warning = "运行覆盖在目录扫描期间已变更；本次刷新未提交，请重新扫描";
                return false;
            }

            _models = new Dictionary<string, IReadOnlyDictionary<string, string>>(
                snapshot.Models, StringComparer.Ordinal);
            _logging = snapshot.Logging?.Clone();
            _version++;
            warning = snapshot.Warning;
            return true;
        }
    }

    /// <summary>运行覆盖中的日志设置；返回 Clone，调用方不能改写存储快照。</summary>
    public LoggingConfig? GetLoggingSnapshot()
    {
        lock (_gate) return _logging?.Clone();
    }

    /// <summary>运行覆盖中存在该模型时返回 true；空 dict 也是有效覆盖。</summary>
    public bool TryGetModelEnv(string modelKey, out IReadOnlyDictionary<string, string> env)
    {
        lock (_gate)
        {
            if (_models.TryGetValue(modelKey, out var found))
            {
                env = found;
                return true;
            }
        }

        env = EmptyEnv;
        return false;
    }

    /// <summary>仅在用户点「恢复配置值」时清除旧「目录」覆盖，其余旧节点保留只读兼容。</summary>
    public bool ClearLegacyDirectories(out string? error)
    {
        lock (_gate)
        {
            error = null;
            try
            {
                if (!File.Exists(FilePath)) return true;
                using var processLock = AtomicJson.AcquireLock(FilePath + ".lock");
                var document = ReadDocument(out _);
                if (!document.Root.Remove("目录")) return true;
                AtomicJson.WriteAtomically(FilePath, document.Root.ToJsonString(WriteOptions));
                _version++;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    private RuntimeOverridesDocument ReadDocument(out string fingerprint)
    {
        if (!File.Exists(FilePath))
        {
            fingerprint = "<missing>";
            return new RuntimeOverridesDocument();
        }

        var bytes = File.ReadAllBytes(FilePath);
        fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        string json;
        using (var stream = new MemoryStream(bytes, writable: false))
        using (var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        {
            json = reader.ReadToEnd();
        }

        var root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        }) as JsonObject ?? throw new InvalidDataException("runtime-overrides.json 根节点不是 JSON 对象");

        RuntimeOverridesDocument document;
        if (root.ContainsKey("模型") || root.ContainsKey("目录") || root.ContainsKey("日志") ||
            !LooksLikeLegacyModelDictionary(root))
        {
            document = new RuntimeOverridesDocument { Root = root };
            document.Models = root["模型"] is JsonObject models
                ? models.Deserialize<Dictionary<string, ModelConfig>>(ReadOptions)
                : null;
            document.Directories = root["目录"] is JsonObject directories
                ? directories.Deserialize<DirectoryOverrides>(ReadOptions)
                : null;
            string? loggingWarning;
            document.Logging = TryReadLogging(root["日志"], out loggingWarning);
            document.Warning = loggingWarning;
        }
        else
        {
            // 兼容直接以模型字典为根的旧格式。
            document = new RuntimeOverridesDocument
            {
                Root = new JsonObject { ["模型"] = root },
                Models = root.Deserialize<Dictionary<string, ModelConfig>>(ReadOptions),
            };
        }

        document.Models ??= new Dictionary<string, ModelConfig>(StringComparer.Ordinal);
        return document;
    }

    private static bool LooksLikeLegacyModelDictionary(JsonObject root)
    {
        return root.Count > 0 && root.All(kv =>
            kv.Value is JsonObject model &&
            (model.Count == 0 || model.ContainsKey("环境变量")));
    }

    private static LoggingConfig? TryReadLogging(JsonNode? node, out string? warning)
    {
        warning = null;
        if (node == null) return null;
        if (node is not JsonObject)
        {
            warning = "runtime-overrides.json 的「日志」节点不是 JSON 对象（已忽略旧日志覆盖，继续使用 config.json）";
            return null;
        }

        try
        {
            return node.Deserialize<LoggingConfig>(ReadOptions);
        }
        catch (Exception ex)
        {
            warning = "runtime-overrides.json 的「日志」节点解析失败"
                + $"（已忽略旧日志覆盖，继续使用 config.json）：{ex.Message}";
            return null;
        }
    }

    private static Dictionary<string, IReadOnlyDictionary<string, string>> BuildSnapshot(
        IReadOnlyDictionary<string, ModelConfig>? models)
    {
        var snapshot = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        if (models == null) return snapshot;

        foreach (var (modelKey, model) in models)
        {
            var env = new Dictionary<string, string>(StringComparer.Ordinal);
            if (model?.EnvVars != null)
            {
                foreach (var (key, value) in model.EnvVars)
                {
                    if (!string.IsNullOrWhiteSpace(key))
                        env[key] = value ?? string.Empty;
                }
            }
            snapshot[modelKey] = env;
        }
        return snapshot;
    }

    private sealed class RuntimeOverridesDocument
    {
        internal JsonObject Root { get; set; } = new();
        internal Dictionary<string, ModelConfig>? Models { get; set; }
        internal DirectoryOverrides? Directories { get; set; }
        internal LoggingConfig? Logging { get; set; }
        internal string? Warning { get; set; }
    }
}

/// <summary>历史运行覆盖的「目录」节点：仅作为 config.json 缺失目录时的只读兜底。</summary>
public sealed class DirectoryOverrides
{
    [JsonPropertyName("引擎目录")] public string? EngineDir { get; set; }
    [JsonPropertyName("模型目录")] public string? ModelDir { get; set; }

    [JsonIgnore] public bool IsEmpty =>
        string.IsNullOrWhiteSpace(EngineDir) && string.IsNullOrWhiteSpace(ModelDir);

    public DirectoryOverrides Clone() => new()
    {
        EngineDir = EngineDir,
        ModelDir = ModelDir,
    };
}

internal sealed record RuntimeOverrideSnapshot(
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Models,
    DirectoryOverrides? Directories,
    LoggingConfig? Logging,
    string? Warning,
    long Version,
    string Fingerprint);
