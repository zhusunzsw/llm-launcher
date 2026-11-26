using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;

namespace LlmLauncher.Core;

/// <summary>程序可写的运行覆盖。根节点与 config.json 的「模型」节点同形，
/// 只保存用户通过环境变量编辑器改过的模型；config.json 本身保持只读。</summary>
internal sealed class RuntimeOverrideStore
{
    private const int LockTimeoutMs = 3000;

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
    private readonly string _lockPath;
    private Dictionary<string, IReadOnlyDictionary<string, string>> _models =
        new(StringComparer.Ordinal);
    private long _version;

    public string FilePath { get; }

    public RuntimeOverrideStore(string appRoot)
    {
        FilePath = Path.Combine(appRoot, "runtime-overrides.json");
        _lockPath = FilePath + ".lock";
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
                    BuildSnapshot(document.Models), document.Directories, null, version, fingerprint);
            }
            catch (Exception ex)
            {
                return new RuntimeOverrideSnapshot(
                    new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal),
                    null,
                    $"runtime-overrides.json 读取/解析失败（已忽略运行覆盖，继续使用 config.json 旧「模型」节点）：{ex.Message}",
                    version, FileFingerprint());
            }
        }
    }

    internal bool TryApplySnapshot(RuntimeOverrideSnapshot snapshot, out string? warning)
    {
        lock (_gate)
        {
            if (snapshot.Version != _version ||
                !string.Equals(snapshot.Fingerprint, FileFingerprint(), StringComparison.Ordinal))
            {
                warning = "运行覆盖在目录扫描期间已变更；本次刷新未提交，请重新扫描";
                return false;
            }

            _models = new Dictionary<string, IReadOnlyDictionary<string, string>>(
                snapshot.Models, StringComparer.Ordinal);
            _version++;
            warning = snapshot.Warning;
            return true;
        }
    }

    /// <summary>运行覆盖中存在该模型时返回 true；空 dict 也是有效覆盖，可屏蔽旧 config 中的环境变量。</summary>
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

    /// <summary>在跨线程/跨进程锁内重新读取、修改并原子替换运行覆盖文件。</summary>
    public bool SaveModelEnv(
        string modelKey,
        IReadOnlyDictionary<string, string> env,
        out string? error)
    {
        lock (_gate)
        {
            error = null;

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                using var processLock = AcquireProcessLock();

                var document = ReadDocument(out _);
                document.Models ??= new Dictionary<string, ModelConfig>(StringComparer.Ordinal);
                document.Models[modelKey] = new ModelConfig
                {
                    EnvVars = env
                        .Where(kv => !string.IsNullOrWhiteSpace(kv.Key))
                        .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
                };

                WriteAtomically(JsonSerializer.Serialize(document, WriteOptions));
                _models = BuildSnapshot(document.Models);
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

    /// <summary>写「目录」运行覆盖：逐键覆盖，值为空 → 删除该键；三项都空 → 删除整个节点。
    /// config.json 永不改写，优先级见 ConfigService.ApplyDirectoryOverrides。</summary>
    public bool SaveDirectories(DirectoryOverrides directories, out string? error)
    {
        lock (_gate)
        {
            error = null;

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                using var processLock = AcquireProcessLock();

                var document = ReadDocument(out _);
                var normalized = new DirectoryOverrides
                {
                    EngineDir = Clean(directories.EngineDir),
                    ModelDir = Clean(directories.ModelDir),
                    TemplateDir = Clean(directories.TemplateDir),
                };
                document.Directories = normalized.IsEmpty ? null : normalized;

                WriteAtomically(JsonSerializer.Serialize(document, WriteOptions));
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

    private static string? Clean(string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : path.Trim();

    private RuntimeOverridesDocument ReadDocument(out string fingerprint)
    {
        if (!File.Exists(FilePath))
        {
            fingerprint = "<missing>";
            return new RuntimeOverridesDocument();
        }

        var bytes = File.ReadAllBytes(FilePath);
        fingerprint = Convert.ToHexString(SHA256.HashData(bytes));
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
        if (root.ContainsKey("模型") || root.ContainsKey("目录"))
        {
            document = new RuntimeOverridesDocument
            {
                Models = root["模型"] is JsonObject models
                    ? models.Deserialize<Dictionary<string, ModelConfig>>(ReadOptions)
                    : null,
                Directories = root["目录"] is JsonObject directories
                    ? directories.Deserialize<DirectoryOverrides>(ReadOptions)
                    : null,
            };
        }
        else
        {
            // 兼容直接以模型字典为根的旧格式；新写入统一使用上面的 {"模型": ...}。
            document = new RuntimeOverridesDocument
            {
                Models = root.Deserialize<Dictionary<string, ModelConfig>>(ReadOptions),
            };
        }

        document.Models ??= new Dictionary<string, ModelConfig>(StringComparer.Ordinal);
        return document;
    }

    private string FileFingerprint()
    {
        try
        {
            if (!File.Exists(FilePath)) return "<missing>";
            return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(FilePath)));
        }
        catch
        {
            return "<unreadable>";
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

    private FileStream AcquireProcessLock()
    {
        var deadline = Environment.TickCount64 + LockTimeoutMs;
        while (true)
        {
            try
            {
                return new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (Environment.TickCount64 < deadline)
            {
                Thread.Sleep(50);
            }
        }
    }

    private void WriteAtomically(string json)
    {
        var directory = Path.GetDirectoryName(FilePath)!;
        var tempPath = Path.Combine(
            directory,
            $".{Path.GetFileName(FilePath)}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (var stream = new FileStream(
                       tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                       bufferSize: 4096, FileOptions.WriteThrough))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, leaveOpen: true))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(FilePath))
                File.Replace(tempPath, FilePath, FilePath + ".bak", ignoreMetadataErrors: true);
            else
                File.Move(tempPath, FilePath);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch
            {
                // 临时文件清理失败不覆盖真正的保存结果。
            }
        }
    }

    private sealed class RuntimeOverridesDocument
    {
        [JsonPropertyName("模型")]
        public Dictionary<string, ModelConfig>? Models { get; set; }

        [JsonPropertyName("目录")]
        public DirectoryOverrides? Directories { get; set; }
    }
}

/// <summary>runtime-overrides.json 的「目录」节点：存在即覆盖 config.json 同名键。
/// 空/缺省 = 该目录仍用 config.json 的值。</summary>
public sealed class DirectoryOverrides
{
    [JsonPropertyName("引擎目录")] public string? EngineDir { get; set; }
    [JsonPropertyName("模型目录")] public string? ModelDir { get; set; }
    [JsonPropertyName("模板目录")] public string? TemplateDir { get; set; }

    [JsonIgnore] public bool IsEmpty =>
        string.IsNullOrWhiteSpace(EngineDir) &&
        string.IsNullOrWhiteSpace(ModelDir) &&
        string.IsNullOrWhiteSpace(TemplateDir);

    public DirectoryOverrides Clone() => new()
    {
        EngineDir = EngineDir,
        ModelDir = ModelDir,
        TemplateDir = TemplateDir,
    };
}

internal sealed record RuntimeOverrideSnapshot(
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Models,
    DirectoryOverrides? Directories,
    string? Warning,
    long Version,
    string Fingerprint);
