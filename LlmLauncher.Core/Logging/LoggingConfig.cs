using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LlmLauncher.Core;

/// <summary>日志配置。三个开关默认均为 false；配置只读，运行期通过内存快照生效。</summary>
public sealed class LoggingConfig
{
    [JsonPropertyName("引擎")] public EngineLoggingConfig Engine { get; set; } = new();
    [JsonPropertyName("软件")] public SoftwareLoggingConfig Software { get; set; } = new();
    [JsonPropertyName("崩溃")] public CrashLoggingConfig Crash { get; set; } = new();
    /// <summary>自定义日志根目录；相对于 AppRoot，为空时使用 AppRoot\logs。</summary>
    [JsonPropertyName("文件夹")] public string Folder { get; set; } = string.Empty;

    public LoggingConfig Clone() => new()
    {
        Engine = Engine?.Clone() ?? new EngineLoggingConfig(),
        Software = Software?.Clone() ?? new SoftwareLoggingConfig(),
        Crash = Crash?.Clone() ?? new CrashLoggingConfig(),
        Folder = Folder,
    };

    /// <summary>修正空节点和越界值；任何非法标量回落对应默认值，不抛异常。</summary>
    public void Normalize()
    {
        Engine ??= new EngineLoggingConfig();
        Software ??= new SoftwareLoggingConfig();
        Crash ??= new CrashLoggingConfig();
        Folder = Folder?.Trim() ?? string.Empty;
        Engine.Normalize();
        Software.Normalize();
        Crash.Normalize();
    }
}

public sealed class EngineLoggingConfig
{
    private const int DefaultRetentionDays = 14;
    private const long DefaultMaxFileBytes = 32L * 1024 * 1024;
    private const long DefaultMaxTotalBytes = 512L * 1024 * 1024;
    private const int DefaultMaxFiles = 64;

    [JsonPropertyName("启用")] public bool Enabled { get; set; } = false;
    [JsonPropertyName("保留天数")] public int RetentionDays { get; set; } = DefaultRetentionDays;
    [JsonPropertyName("单文件字节")] public long MaxFileBytes { get; set; } = DefaultMaxFileBytes;
    [JsonPropertyName("总容量字节")] public long MaxTotalBytes { get; set; } = DefaultMaxTotalBytes;
    [JsonPropertyName("文件数上限")] public int MaxFiles { get; set; } = DefaultMaxFiles;

    public EngineLoggingConfig Clone() => new()
    {
        Enabled = Enabled,
        RetentionDays = RetentionDays,
        MaxFileBytes = MaxFileBytes,
        MaxTotalBytes = MaxTotalBytes,
        MaxFiles = MaxFiles,
    };

    public void Normalize()
    {
        RetentionDays = NormalizeInt(RetentionDays, 1, 36_500, DefaultRetentionDays);
        MaxFileBytes = NormalizeLong(MaxFileBytes, 1L, 1024L * 1024 * 1024, DefaultMaxFileBytes);
        MaxTotalBytes = NormalizeLong(MaxTotalBytes, 1L, 64L * 1024 * 1024 * 1024, DefaultMaxTotalBytes);
        MaxFiles = NormalizeInt(MaxFiles, 1, 100_000, DefaultMaxFiles);
        // 单文件上限高于总上限时没有可执行意义；保留单文件值并放宽总配额。
        if (MaxTotalBytes < MaxFileBytes) MaxTotalBytes = MaxFileBytes;
    }

    private static int NormalizeInt(int value, int min, int max, int fallback)
        => value >= min && value <= max ? value : fallback;

    private static long NormalizeLong(long value, long min, long max, long fallback)
        => value >= min && value <= max ? value : fallback;
}

public sealed class SoftwareLoggingConfig
{
    private const int DefaultRetentionDays = 30;
    private const long DefaultMaxFileBytes = 8L * 1024 * 1024;
    private const long DefaultMaxTotalBytes = 128L * 1024 * 1024;
    private const int DefaultMaxFiles = 128;

    [JsonPropertyName("启用")] public bool Enabled { get; set; } = false;
    [JsonPropertyName("保留天数")] public int RetentionDays { get; set; } = DefaultRetentionDays;
    [JsonPropertyName("单文件字节")] public long MaxFileBytes { get; set; } = DefaultMaxFileBytes;
    [JsonPropertyName("总容量字节")] public long MaxTotalBytes { get; set; } = DefaultMaxTotalBytes;
    [JsonPropertyName("文件数上限")] public int MaxFiles { get; set; } = DefaultMaxFiles;

    public SoftwareLoggingConfig Clone() => new()
    {
        Enabled = Enabled,
        RetentionDays = RetentionDays,
        MaxFileBytes = MaxFileBytes,
        MaxTotalBytes = MaxTotalBytes,
        MaxFiles = MaxFiles,
    };

    public void Normalize()
    {
        RetentionDays = NormalizeInt(RetentionDays, 1, 36_500, DefaultRetentionDays);
        MaxFileBytes = NormalizeLong(MaxFileBytes, 1L, 1024L * 1024 * 1024, DefaultMaxFileBytes);
        MaxTotalBytes = NormalizeLong(MaxTotalBytes, 1L, 64L * 1024 * 1024 * 1024, DefaultMaxTotalBytes);
        MaxFiles = NormalizeInt(MaxFiles, 1, 100_000, DefaultMaxFiles);
        if (MaxTotalBytes < MaxFileBytes) MaxTotalBytes = MaxFileBytes;
    }

    private static int NormalizeInt(int value, int min, int max, int fallback)
        => value >= min && value <= max ? value : fallback;

    private static long NormalizeLong(long value, long min, long max, long fallback)
        => value >= min && value <= max ? value : fallback;
}

public sealed class CrashLoggingConfig
{
    private const int DefaultKeepFiles = 5;

    [JsonPropertyName("启用")] public bool Enabled { get; set; } = false;
    [JsonPropertyName("保留份数")] public int KeepFiles { get; set; } = DefaultKeepFiles;

    public CrashLoggingConfig Clone() => new()
    {
        Enabled = Enabled,
        KeepFiles = KeepFiles,
    };

    public void Normalize()
        => KeepFiles = KeepFiles is >= 1 and <= 10_000 ? KeepFiles : DefaultKeepFiles;
}

/// <summary>一次引擎运行的文件头身份快照。</summary>
public sealed class EngineLogMetadata
{
    public long RunId { get; set; }
    public string Engine { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string Preset { get; set; } = string.Empty;
}

/// <summary>日志健康快照。计数只在当前会话内统计，Degraded 表示已发生不可恢复写入故障。</summary>
public sealed class LogFileHealth
{
    public bool Degraded { get; set; }
    public long DroppedLines { get; set; }
    public long TruncatedLines { get; set; }
    public long WriteFailures { get; set; }
    public string? LastError { get; set; }
}

internal static class LoggingConfigSelfTest
{
    internal static void RunSelfTest()
    {
        var config = new LoggingConfig();
        Check(!config.Engine.Enabled && !config.Software.Enabled && !config.Crash.Enabled, "logging defaults off");
        Check(config.Engine.MaxFileBytes == 32L * 1024 * 1024, "engine file default");
        Check(config.Software.MaxTotalBytes == 128L * 1024 * 1024, "software total default");
        Check(config.Crash.KeepFiles == 5, "crash default");
        Check(config.Folder.Length == 0, "log folder default");

        config.Engine.RetentionDays = 0;
        config.Engine.MaxFileBytes = -1;
        config.Engine.MaxTotalBytes = long.MaxValue;
        config.Engine.MaxFiles = 0;
        config.Software.MaxFileBytes = 4096;
        config.Software.MaxTotalBytes = 1;
        config.Crash.KeepFiles = -1;
        config.Folder = "  ";
        config.Normalize();
        Check(config.Engine.RetentionDays == 14, "retention fallback");
        Check(config.Engine.MaxFileBytes == 32L * 1024 * 1024, "file bytes fallback");
        Check(config.Engine.MaxTotalBytes == 512L * 1024 * 1024, "total bytes fallback");
        Check(config.Engine.MaxFiles == 64, "file count fallback");
        Check(config.Software.MaxFileBytes == 4096 && config.Software.MaxTotalBytes == 4096,
            "total follows file limit");
        Check(config.Crash.KeepFiles == 5, "crash fallback");
        Check(config.Folder.Length == 0, "blank log folder normalized");

        var clone = config.Clone();
        clone.Engine.Enabled = true;
        Check(!config.Engine.Enabled, "clone is deep");

        var json = JsonSerializer.Serialize(new { 日志 = new LoggingConfig() });
        using (var document = JsonDocument.Parse(json))
        {
            var root = document.RootElement;
            Check(root.TryGetProperty("日志", out var logging), "root chinese json key");
            Check(logging.TryGetProperty("引擎", out var engine), "engine chinese json key");
            Check(logging.TryGetProperty("软件", out var software), "software chinese json key");
            Check(logging.TryGetProperty("崩溃", out var crash), "crash chinese json key");
            Check(engine.TryGetProperty("启用", out _) &&
                  engine.TryGetProperty("保留天数", out _) &&
                  engine.TryGetProperty("单文件字节", out _) &&
                  engine.TryGetProperty("总容量字节", out _) &&
                  engine.TryGetProperty("文件数上限", out _), "engine chinese json keys");
            Check(software.TryGetProperty("启用", out _) &&
                  software.TryGetProperty("保留天数", out _) &&
                  software.TryGetProperty("单文件字节", out _) &&
                  software.TryGetProperty("总容量字节", out _) &&
                  software.TryGetProperty("文件数上限", out _), "software chinese json keys");
            Check(crash.TryGetProperty("启用", out _) && crash.TryGetProperty("保留份数", out _),
                "crash chinese json keys");
            Check(logging.TryGetProperty("文件夹", out _), "log folder chinese json key");
        }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("LoggingConfig selftest failed: " + name);
    }
}
