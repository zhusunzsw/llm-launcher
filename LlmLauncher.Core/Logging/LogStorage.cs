using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using IO = System.IO;

namespace LlmLauncher.Core;

/// <summary>引擎与软件日志共用的路径、有界队列和保留策略实现。</summary>
internal static class LogStorage
{
    internal const int FileBufferBytes = 64 * 1024;
    internal const int FlushIntervalMs = 1000;
    internal const int EngineLineLimitBytes = 32 * 1024;
    internal const long MiB = 1024L * 1024;

    private static readonly object CleanupGate = new();
    private static readonly Regex EngineFileName = new(
        @"^engine-\d{8}-\d{6}-\d{3}-pid\d+-r(?<run>-?\d+)-s(?<part>\d+)\.log$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>日志根目录：默认 AppRoot\logs；自定义文件夹按 AppRoot 解析，绝对路径原样使用。</summary>
    internal static string ResolveLogsRoot(string appRoot, string? folder)
    {
        var root = appRoot?.Trim() ?? string.Empty;
        var custom = folder?.Trim() ?? string.Empty;
        if (custom.Length == 0)
            return root.Length == 0 ? string.Empty : IO.Path.Combine(root, "logs");
        return IO.Path.IsPathRooted(custom) ? custom : IO.Path.Combine(root, custom);
    }

    internal static string MonthlyDirectory(string logsRoot, bool software, DateTime localNow)
        => IO.Path.Combine(
            logsRoot,
            software ? "software" : "engine",
            localNow.ToString("yyyy", CultureInfo.InvariantCulture),
            localNow.ToString("MM", CultureInfo.InvariantCulture));

    internal static string BuildEnginePath(string directory, DateTime localNow, long runId, int part)
        => IO.Path.Combine(
            directory,
            string.Create(CultureInfo.InvariantCulture,
                $"engine-{localNow:yyyyMMdd-HHmmss-fff}-pid{Environment.ProcessId}-r{runId}-s{part}.log"));

    internal static string BuildSoftwarePath(string directory, DateTime localNow, int part)
        => IO.Path.Combine(
            directory,
            string.Create(CultureInfo.InvariantCulture,
                $"software-{localNow:yyyyMMdd-HHmmss-fff}-pid{Environment.ProcessId}-s{part}.log"));

    internal static IReadOnlyList<string> GetEngineRunFiles(string logsRoot, long runId)
        => EnumerateEngineFiles(logsRoot)
           .Where(file => file.RunId == runId)
           .OrderBy(file => file.Part)
           .ThenBy(file => file.FullPath, StringComparer.OrdinalIgnoreCase)
           .Select(file => file.FullPath)
           .ToArray();

    internal static int GetNextEnginePart(string logsRoot, long runId)
    {
        var maxPart = EnumerateEngineFiles(logsRoot)
            .Where(file => file.RunId == runId)
            .Select(file => file.Part)
            .DefaultIfEmpty(-1)
            .Max();
        if (maxPart >= 100_000) throw new IOException("日志分片编号超出上限");
        return maxPart + 1;
    }

    internal static long? FindLatestEndedEngineRun(string logsRoot)
    {
        try
        {
            var groups = EnumerateEngineFiles(logsRoot)
               .Where(file => file.RunId is long)
               .GroupBy(file => file.RunId)
               .OrderByDescending(group => group.Max(file => file.LastWriteUtc))
               .ThenByDescending(group => group.Key);
            foreach (var group in groups)
            {
                var last = group.OrderByDescending(file => file.Part)
                                .ThenByDescending(file => file.LastWriteUtc)
                                .First();
                if (ReadEndState(last.FullPath) is not null)
                    return group.Key;
            }
        }
        catch { }
        return null;
    }

    private static (string State, int? ExitCode)? ReadEndState(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 1);
            if (stream.Length == 0) return null;
            stream.Seek(Math.Max(0, stream.Length - 4096), SeekOrigin.Begin);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 1024, leaveOpen: true);
            var lines = reader.ReadToEnd().Split(Environment.NewLine, StringSplitOptions.None);
            for (var i = lines.Length - 1; i >= 0; i--)
            {
                var line = lines[i];
                if (!line.StartsWith("# EndRun ", StringComparison.Ordinal)) continue;
                var stateStart = line.IndexOf(" state=", StringComparison.Ordinal) + 7;
                var stateEnd = line.IndexOf(" exitCode=", stateStart, StringComparison.Ordinal);
                var codeStart = stateEnd + 10;
                var codeEnd = line.IndexOf(" dropped=", codeStart, StringComparison.Ordinal);
                if (stateStart < 7 || stateEnd < stateStart || codeEnd < codeStart) return null;
                var state = line[stateStart..stateEnd];
                var codeText = line[codeStart..codeEnd];
                int? exitCode = codeText == "null" ? null : int.TryParse(codeText, out var code) ? code : -1;
                return (state, exitCode);
            }
        }
        catch { }
        return null;
    }

    internal static bool IsNormalEndState(string? endState, int? exitCode)
    {
        // 白名单而不是“不含异常词即正常”：配置分段、未知状态和拼写变体都不能污染完成判定。
        var state = (endState ?? string.Empty).Trim().ToLowerInvariant();
        return state switch
        {
            "completed" or "normal" or "success" => exitCode is null or 0,
            // 主动 Stop 走 stopped；Windows taskkill 常返回 1，但仍是我方请求的正常停止。
            "stopped" => true,
            _ => false,
        };
    }

    internal static void CleanupEngine(
        string logsRoot,
        EngineLoggingConfig options,
        IReadOnlyCollection<long> protectedRunIds,
        IReadOnlyCollection<string> protectedPaths)
    {
        if (!options.Enabled) return;
        lock (CleanupGate)
        {
            try
            {
                CleanupFiles(
                    EnumerateEngineFiles(logsRoot),
                    options.RetentionDays,
                    options.MaxTotalBytes,
                    options.MaxFiles,
                    new HashSet<long>(protectedRunIds),
                    new HashSet<string>(protectedPaths.Select(PathKey), StringComparer.OrdinalIgnoreCase),
                    DateTime.UtcNow);
            }
            catch { }
        }
    }

    internal static void CleanupSoftware(
        string logsRoot,
        SoftwareLoggingConfig options,
        IReadOnlyCollection<string> protectedPaths)
    {
        if (!options.Enabled) return;
        lock (CleanupGate)
        {
            try
            {
                CleanupFiles(
                    EnumerateSoftwareFiles(logsRoot),
                    options.RetentionDays,
                    options.MaxTotalBytes,
                    options.MaxFiles,
                    new HashSet<long>(),
                    new HashSet<string>(protectedPaths.Select(PathKey), StringComparer.OrdinalIgnoreCase),
                    DateTime.UtcNow);
            }
            catch { }
        }
    }

    internal static long EstimateStringMemoryBytes(string value)
    {
        // 64 位 .NET 的字符串对象头为 24 字节，UTF-16 载荷以 8 字节对齐。
        var raw = 24L + ((long)value.Length + 1L) * 2L;
        return (raw + 7L) & ~7L;
    }

    internal static int Utf8LineBytes(string value)
        => Encoding.UTF8.GetByteCount(value) + Encoding.UTF8.GetByteCount(Environment.NewLine);

    internal static string TruncateUtf8(string value, int maxBytes, out bool truncated)
    {
        truncated = false;
        if (maxBytes <= 0) return string.Empty;
        if ((long)value.Length * 3L <= maxBytes) return value;
        var bytes = 0;
        var index = 0;
        while (index < value.Length)
        {
            var count = char.IsHighSurrogate(value[index]) && index + 1 < value.Length &&
                        char.IsLowSurrogate(value[index + 1]) ? 2 : 1;
            var charBytes = Encoding.UTF8.GetByteCount(value, index, count);
            if (bytes + charBytes > maxBytes)
            {
                truncated = true;
                return value[..index];
            }
            bytes += charBytes;
            index += count;
        }
        return value;
    }

    internal static string FormatTimestamp(DateTimeOffset value)
        => value.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture);

    internal static string EscapeEngineLine(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.Replace("\r", "\\r", StringComparison.Ordinal)
                    .Replace("\n", "\\n", StringComparison.Ordinal)
                    .Replace("\0", "\\0", StringComparison.Ordinal);
    }

    /// <summary>软件日志字段转义。反斜杠也转义，避免调用方原文中的 \n 与真实换行混淆。</summary>
    internal static string EscapeField(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        StringBuilder? builder = null;
        var cursor = 0;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            var replacement = c switch
            {
                '\\' => "\\\\",
                '\r' => "\\r",
                '\n' => "\\n",
                '\t' => "\\t",
                '\u2028' => "\\u2028",
                '\u2029' => "\\u2029",
                _ when char.IsControl(c) => "\\u" + ((int)c).ToString("X4", CultureInfo.InvariantCulture),
                _ => null,
            };
            if (replacement is null) continue;
            builder ??= new StringBuilder(value.Length + 8);
            builder.Append(value, cursor, i - cursor);
            builder.Append(replacement);
            cursor = i + 1;
        }

        if (builder is null) return value;
        builder.Append(value, cursor, value.Length - cursor);
        return builder.ToString();
    }

    internal static string LimitField(string value, int maxChars)
        => value.Length <= maxChars ? value : value[..maxChars];

    internal static string ErrorText(Exception exception)
        => LimitField(EscapeField(exception.Message), 1024);

    private static List<LogFileDescriptor> EnumerateEngineFiles(string logsRoot)
    {
        var files = new List<LogFileDescriptor>();
        AddFiles(files, IO.Path.Combine(logsRoot, "engine"), "engine-*.log", SearchOption.AllDirectories, engine: true);
        // 旧版根目录 logs/engine-*.log 不迁移，但保留策略必须把它算进去。
        AddFiles(files, logsRoot, "engine-*.log", SearchOption.TopDirectoryOnly, engine: true);
        return files;
    }

    private static List<LogFileDescriptor> EnumerateSoftwareFiles(string logsRoot)
    {
        var files = new List<LogFileDescriptor>();
        AddFiles(
            files,
            IO.Path.Combine(logsRoot, "software"),
            "software-*.log",
            SearchOption.AllDirectories,
            engine: false);
        return files;
    }

    private static void AddFiles(
        List<LogFileDescriptor> files,
        string directory,
        string pattern,
        SearchOption searchOption,
        bool engine)
    {
        try
        {
            if (!Directory.Exists(directory)) return;
            foreach (var path in Directory.EnumerateFiles(directory, pattern, searchOption))
            {
                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists) continue;
                    var runId = engine ? ParseRunId(info.Name) : null;
                    files.Add(new LogFileDescriptor(
                        info.FullName,
                        info.Length,
                        info.LastWriteTimeUtc,
                        runId,
                        engine ? ParsePart(info.Name) : 0));
                }
                catch { }
            }
        }
        catch { }
    }

    private static long? ParseRunId(string fileName)
    {
        var match = EngineFileName.Match(fileName);
        return match.Success &&
               long.TryParse(match.Groups["run"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var runId)
            ? runId
            : null;
    }

    private static int ParsePart(string fileName)
    {
        var match = EngineFileName.Match(fileName);
        return match.Success &&
               int.TryParse(match.Groups["part"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var part)
            ? part
            : 0;
    }

    private static void CleanupFiles(
        List<LogFileDescriptor> files,
        int retentionDays,
        long maxTotalBytes,
        int maxFiles,
        HashSet<long> protectedRunIds,
        HashSet<string> protectedPaths,
        DateTime nowUtc)
    {
        if (files.Count == 0) return;
        var cutoffUtc = nowUtc.AddDays(-retentionDays);
        var groups = new Dictionary<string, List<LogFileDescriptor>>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;
        foreach (var file in files)
        {
            totalBytes += file.Length;
            // 只有带 RunId 的新引擎文件按运行分组；旧根文件和无 RunId 文件各自独立。
            var key = file.RunId is long runId
                ? "run:" + runId.ToString(CultureInfo.InvariantCulture)
                : "file:" + file.FullPath;
            if (!groups.TryGetValue(key, out var group))
            {
                group = new List<LogFileDescriptor>();
                groups.Add(key, group);
            }
            group.Add(file);
        }

        var ordered = groups.Values
            .Select(group => new FileGroup(group))
            .OrderBy(group => group.OldestWriteUtc)
            .ThenBy(group => group.OldestPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var fileCount = files.Count;
        foreach (var group in ordered)
        {
            var expired = group.OldestWriteUtc < cutoffUtc;
            if (!expired && totalBytes <= maxTotalBytes && fileCount <= maxFiles) break;
            if (group.RunId is long protectedRun && protectedRunIds.Contains(protectedRun)) continue;
            if (group.Files.Any(file => protectedPaths.Contains(PathKey(file.FullPath)))) continue;

            if (!TryDeleteGroup(group.Files, out var removedCount, out var removedBytes)) continue;
            totalBytes = Math.Max(0, totalBytes - removedBytes);
            fileCount = Math.Max(0, fileCount - removedCount);
        }
    }

    private static bool TryDeleteGroup(
        IReadOnlyList<LogFileDescriptor> files,
        out int removedCount,
        out long removedBytes)
    {
        removedCount = 0;
        removedBytes = 0;
        if (files.Count == 0) return false;

        // 先确认整组都能独占打开，并在删除完成前持有句柄。FileShare.Delete 允许路径删除，
        // 但拒绝其他进程随后打开写入，避免“预检后恰好有人启动写入”的竞态。
        var probes = new List<FileStream>(files.Count);
        try
        {
            foreach (var file in files)
            {
                probes.Add(new FileStream(
                    file.FullPath, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete, bufferSize: 1));
            }
        }
        catch
        {
            foreach (var probe in probes) probe.Dispose();
            return false;
        }

        try
        {
            foreach (var file in files)
            {
                try
                {
                    File.Delete(file.FullPath);
                    removedCount++;
                    removedBytes += file.Length;
                }
                catch { }
            }
        }
        finally
        {
            foreach (var probe in probes) probe.Dispose();
        }
        return removedCount > 0;
    }

    private static string PathKey(string path)
    {
        try { return IO.Path.GetFullPath(path); }
        catch { return path; }
    }

    internal static void RunSelfTest()
    {
        LoggingConfigSelfTest.RunSelfTest();

        var stamp = new DateTime(2026, 11, 27, 15, 30, 25, 123, DateTimeKind.Local);
        var enginePath = BuildEnginePath("dir", stamp, 42, 7);
        Check(ResolveLogsRoot("app", "") == IO.Path.Combine("app", "logs"), "default log folder");
        Check(ResolveLogsRoot("", "") == string.Empty, "empty app root");
        Check(ResolveLogsRoot("app", "  my logs  ") == IO.Path.Combine("app", "my logs"), "relative log folder");
        Check(ResolveLogsRoot("app", IO.Path.Combine("D:", "logs")) == IO.Path.Combine("D:", "logs"), "absolute log folder");
        Check(IO.Path.GetFileName(enginePath) ==
              $"engine-20261127-153025-123-pid{Environment.ProcessId}-r42-s7.log",
            "engine file name");
        var softwarePath = BuildSoftwarePath("dir", stamp, 3);
        Check(IO.Path.GetFileName(softwarePath) ==
              $"software-20261127-153025-123-pid{Environment.ProcessId}-s3.log",
            "software file name");
        Check(ParseRunId(IO.Path.GetFileName(enginePath)) == 42, "run id parse");
        Check(ParsePart(IO.Path.GetFileName(enginePath)) == 7, "part parse");
        Check(IsNormalEndState("completed", 0) && IsNormalEndState("stopped", 1),
              "normal end state whitelist");
        Check(!IsNormalEndState("logging-disabled", null) &&
              !IsNormalEndState("settings-changed", null) &&
              !IsNormalEndState("superseded", null) &&
              !IsNormalEndState("failed", 1) && !IsNormalEndState("completed", 1),
              "configuration and failure end states are abnormal");
        Check(EscapeField("a\r\nb\tc\u0001\\n") == "a\\r\\nb\\tc\\u0001\\\\n", "field escaping");
        var clippedText = TruncateUtf8("a😀b", 5, out var didClip);
        Check(didClip && clippedText == "a😀", "utf8 truncation does not split surrogate pair");
        var exactText = TruncateUtf8("abc", 3, out var exactTruncated);
        Check(!exactTruncated && exactText == "abc", "utf8 exact limit");

        using (var queue = new BoundedLogQueue(capacity: 2, maxStringBytes: EstimateStringMemoryBytes("aa")))
        {
            Check(queue.TryAdd("aa", flushImmediately: false), "queue first");
            Check(!queue.TryAdd("aa", flushImmediately: false), "queue byte cap");
        }
        using (var queue = new BoundedLogQueue(capacity: 2, maxStringBytes: 40))
        {
            var barrier = new FlushBarrier();
            Check(queue.TryAddBarrier(barrier, TimeSpan.Zero), "barrier first");
            Check(queue.TryAdd("aa", flushImmediately: false), "queue text after barrier");
            Check(queue.TryTake(out var marker, 0) && marker.Barrier == barrier, "barrier order");
            Check(!queue.TryAdd("aa", flushImmediately: false), "barrier does not consume byte budget");
        }
        using (var queue = new BoundedLogQueue(capacity: 2, maxStringBytes: long.MaxValue))
        {
            Check(queue.TryAdd("a", flushImmediately: false), "queue count first");
            Check(queue.TryAdd("b", flushImmediately: false), "queue count second");
            Check(!queue.TryAdd("c", flushImmediately: false), "queue count cap");
            queue.Complete();
            Check(queue.TryTake(out var first, 0) && first.Text == "a", "queue order first");
            Check(queue.TryTake(out var second, 0) && second.Text == "b", "queue order second");
            Check(!queue.TryTake(out _, 0) && queue.IsCompleted, "queue completed");
        }

        RunEngineRunIndexSelfTest();
        RunLockedGroupCleanupSelfTest();
    }

    private static void RunEngineRunIndexSelfTest()
    {
        var root = IO.Path.Combine(IO.Path.GetTempPath(), "llm-log-index-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            var firstDirectory = MonthlyDirectory(root, software: false, new DateTime(2026, 11, 30, 23, 59, 0));
            var secondDirectory = MonthlyDirectory(root, software: false, new DateTime(2026, 12, 1, 0, 0, 0));
            Directory.CreateDirectory(firstDirectory);
            Directory.CreateDirectory(secondDirectory);
            var first = BuildEnginePath(firstDirectory, new DateTime(2026, 11, 30, 23, 59, 0), 910, 0);
            var second = BuildEnginePath(secondDirectory, new DateTime(2026, 12, 1, 0, 0, 0), 910, 7);
            File.WriteAllText(first, "# EndRun state=completed exitCode=0 dropped=0 truncated=0 writeFailures=0\n", new UTF8Encoding(false));
            File.WriteAllText(second, "# EndRun state=failed exitCode=1 dropped=0 truncated=0 writeFailures=0\n", new UTF8Encoding(false));
            File.SetLastWriteTimeUtc(first, new DateTime(2026, 11, 30, 23, 59, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(second, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));

            Check(GetNextEnginePart(root, 910) == 8, "new session inherits maximum part");
            Check(GetNextEnginePart(root, 911) == 0, "new run starts at part zero");
            Check(GetEngineRunFiles(root, 910).SequenceEqual(new[] { first, second }),
                  "run files recurse across months in numeric part order");
            Check(FindLatestEndedEngineRun(root) == 910,
                  "latest ended run uses final failed segment, not earlier normal segment");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static void RunLockedGroupCleanupSelfTest()
    {
        var root = IO.Path.Combine(IO.Path.GetTempPath(), "llm-log-cleanup-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            var directory = MonthlyDirectory(root, software: false, DateTime.Now);
            Directory.CreateDirectory(directory);
            var first = BuildEnginePath(directory, DateTime.Now, 900, 0);
            var second = BuildEnginePath(directory, DateTime.Now, 900, 1);
            File.WriteAllText(first, "first", new UTF8Encoding(false));
            File.WriteAllText(second, "second", new UTF8Encoding(false));
            File.SetLastWriteTimeUtc(first, DateTime.UtcNow.AddDays(-10));
            File.SetLastWriteTimeUtc(second, DateTime.UtcNow.AddDays(-10));
            var options = new EngineLoggingConfig { Enabled = true, RetentionDays = 1 };

            using (var active = new FileStream(first, FileMode.Open, FileAccess.Write, FileShare.Read))
            {
                CleanupEngine(root, options, Array.Empty<long>(), Array.Empty<string>());
                Check(File.Exists(first) && File.Exists(second), "active segment protects whole run group");
            }

            CleanupEngine(root, options, Array.Empty<long>(), Array.Empty<string>());
            Check(!File.Exists(first) && !File.Exists(second), "closed run group deleted together");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("LogStorage selftest failed: " + name);
    }

    private sealed record LogFileDescriptor(
        string FullPath,
        long Length,
        DateTime LastWriteUtc,
        long? RunId,
        int Part);

    private sealed class FileGroup
    {
        internal FileGroup(List<LogFileDescriptor> files)
        {
            Files = files;
            RunId = files[0].RunId;
            OldestWriteUtc = files.Min(file => file.LastWriteUtc);
            OldestPath = files.OrderBy(file => file.LastWriteUtc)
                              .ThenBy(file => file.FullPath, StringComparer.OrdinalIgnoreCase)
                              .First().FullPath;
        }

        internal IReadOnlyList<LogFileDescriptor> Files { get; }
        internal long? RunId { get; }
        internal DateTime OldestWriteUtc { get; }
        internal string OldestPath { get; }
    }
}

internal readonly record struct LogQueueItem(string Text, bool FlushImmediately, FlushBarrier? Barrier = null);

internal sealed class FlushBarrier
{
    private readonly ManualResetEventSlim _completed = new(false);

    internal bool Success { get; private set; }

    internal bool Wait(TimeSpan timeout) => _completed.Wait(timeout);

    internal void Complete(bool success)
    {
        Success = success;
        _completed.Set();
    }
}

internal sealed class HealthEventDispatcher
{
    private readonly object _gate = new();
    private LogFileHealth? _pending;
    private Action<LogFileHealth>? _target;
    private int _scheduled;

    internal void Publish(LogFileHealth health, Action<LogFileHealth> target)
    {
        lock (_gate)
        {
            _pending = health;
            _target = target;
        }
        if (Interlocked.CompareExchange(ref _scheduled, 1, 0) != 0) return;
        try { ThreadPool.QueueUserWorkItem(_ => Drain()); }
        catch { Volatile.Write(ref _scheduled, 0); }
    }

    private void Drain()
    {
        while (true)
        {
            LogFileHealth? health;
            Action<LogFileHealth>? target;
            lock (_gate)
            {
                health = _pending;
                target = _target;
                _pending = null;
                _target = null;
            }

            if (health is null || target is null)
            {
                Volatile.Write(ref _scheduled, 0);
                lock (_gate)
                {
                    if (_pending is null) return;
                }
                if (Interlocked.CompareExchange(ref _scheduled, 1, 0) != 0) return;
                continue;
            }

            try { target(health); } catch { }
        }
    }
}

/// <summary>同时按条数和 UTF-16 字符串实际分配量限流；丢弃只在此处返回失败，由会话统一记账。</summary>
internal sealed class BoundedLogQueue : IDisposable
{
    private readonly BlockingCollection<LogQueueItem> _queue;
    private readonly object _gate = new();
    private readonly int _capacity;
    private readonly long _maxStringBytes;
    private long _count;
    private long _stringBytes;
    private bool _completed;

    internal BoundedLogQueue(int capacity, long maxStringBytes)
    {
        _capacity = capacity;
        _maxStringBytes = maxStringBytes;
        _queue = new BlockingCollection<LogQueueItem>(capacity);
    }

    internal bool TryAdd(string text, bool flushImmediately)
    {
        var bytes = LogStorage.EstimateStringMemoryBytes(text);
        lock (_gate)
        {
            if (_completed || _count >= _capacity || bytes > _maxStringBytes ||
                _stringBytes > _maxStringBytes - bytes)
                return false;
            try
            {
                if (!_queue.TryAdd(new LogQueueItem(text, flushImmediately))) return false;
            }
            catch (InvalidOperationException) { return false; }

            _count++;
            _stringBytes += bytes;
            return true;
        }
    }

    internal bool TryTake(out LogQueueItem item, int millisecondsTimeout)
    {
        if (!_queue.TryTake(out item, millisecondsTimeout))
        {
            item = default;
            return false;
        }

        lock (_gate)
        {
            _count = Math.Max(0, _count - 1);
            if (item.Barrier is null)
                _stringBytes = Math.Max(0, _stringBytes - LogStorage.EstimateStringMemoryBytes(item.Text));
            Monitor.PulseAll(_gate);
        }
        return true;
    }

    /// <summary>屏障不占字符串字节额度；队列满时只允许 Flush 调用方有界等待，绝不阻塞普通 Write。</summary>
    internal bool TryAddBarrier(FlushBarrier barrier, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        lock (_gate)
        {
            while (true)
            {
                if (_completed) return false;
                if (_count < _capacity)
                {
                    try
                    {
                        if (_queue.TryAdd(new LogQueueItem(string.Empty, false, barrier)))
                        {
                            _count++;
                            return true;
                        }
                    }
                    catch (InvalidOperationException) { return false; }
                }

                var remaining = timeout - stopwatch.Elapsed;
                if (remaining <= TimeSpan.Zero) return false;
                if (remaining > TimeSpan.FromMilliseconds(int.MaxValue))
                    remaining = TimeSpan.FromMilliseconds(int.MaxValue);
                Monitor.Wait(_gate, remaining);
            }
        }
    }

    internal bool IsCompleted
    {
        get { lock (_gate) return _completed; }
    }

    internal void Complete()
    {
        lock (_gate)
        {
            if (_completed) return;
            _completed = true;
            try { _queue.CompleteAdding(); }
            catch (ObjectDisposedException) { }
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>只允许拥有队列的 worker 在排空后调用。</summary>
    public void Dispose() => _queue.Dispose();
}
