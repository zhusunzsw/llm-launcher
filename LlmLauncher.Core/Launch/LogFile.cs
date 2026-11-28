using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using IO = System.IO;

namespace LlmLauncher.Core;

/// <summary>
/// 引擎日志文件 sink。生产者只格式化并尝试写入有界队列；目录、文件、轮转、清理和 Flush
/// 都在每会话自己的 worker 上完成。写入故障会熔断该会话，但绝不回压或抛给调用方。
/// </summary>
public sealed class LogFile : IDisposable
{
    private const int QueueCapacity = 16_384;
    private const long QueueStringBytes = 16L * 1024 * 1024;
    private static readonly TimeSpan DefaultDrainTimeout = TimeSpan.FromSeconds(3);

    private readonly object _gate = new();
    private readonly object _endedRunGate = new();
    private readonly HashSet<Session> _sessions = new();
    private readonly Dictionary<long, int> _lastReservedPart = new();
    private readonly HealthEventDispatcher _healthEvents = new();
    private readonly Func<DateTime> _partClock;
    private Session? _session;
    private long? _lastEndedRunId;
    private bool _endedRunRestored;
    private string _appRoot = string.Empty;
    private LogFileHealth _lastHealth = new();
    private bool _disposed;

    public LogFile() : this(() => DateTime.Now) { }

    // 仅供纯逻辑自检注入分片时钟；生产调用仍使用系统本地时间。
    internal LogFile(Func<DateTime> partClock)
    {
        _partClock = partClock ?? (() => DateTime.Now);
    }

    /// <summary>当前会话最新分片路径；尚未建立可用会话时为空。</summary>
    public string Path
    {
        get { lock (_gate) return _session?.Path ?? string.Empty; }
    }

    /// <summary>当前会话的 yyyy/MM 目录。</summary>
    public string RunDirectory
    {
        get { lock (_gate) return _session?.RunDirectory ?? string.Empty; }
    }

    public bool IsOpen
    {
        get
        {
            lock (_gate)
                return _session is { Accepting: true, Broken: false };
        }
    }

    public LogFileHealth Health
    {
        get
        {
            lock (_gate)
                return _session?.Snapshot() ?? CopyHealth(_lastHealth);
        }
    }

    public event Action<LogFileHealth>? HealthChanged;

    /// <summary>原子替换当前会话。旧会话只接收 superseded 结束标记，不在此等待收尾。</summary>
    public void Begin(string appRoot, EngineLogMetadata metadata, EngineLoggingConfig options, string? folder = null)
    {
        var normalized = (options ?? new EngineLoggingConfig()).Clone();
        normalized.Normalize();
        // 配置里的自定义文件夹只在这里解析一次；会话内部的 AppRoot 就是实际日志根目录。
        var logsRoot = LogStorage.ResolveLogsRoot(appRoot, folder);

        lock (_gate)
        {
            _appRoot = logsRoot;
            if (_disposed) return;
        }

        if (!normalized.Enabled)
        {
            ReplaceWithoutSession(logsRoot, new LogFileHealth());
            return;
        }

        if (string.IsNullOrWhiteSpace(logsRoot))
        {
            ReplaceWithoutSession(logsRoot, new LogFileHealth
            {
                Degraded = true,
                WriteFailures = 1,
                LastError = "日志根目录为空",
            });
            return;
        }

        metadata ??= new EngineLogMetadata();
        var snapshot = new EngineLogMetadata
        {
            RunId = metadata.RunId,
            Engine = metadata.Engine ?? string.Empty,
            Model = metadata.Model ?? string.Empty,
            Preset = metadata.Preset ?? string.Empty,
        };

        Session session;
        try
        {
            session = new Session(this, logsRoot, snapshot, normalized);
        }
        catch (Exception ex)
        {
            ReplaceWithoutSession(logsRoot, new LogFileHealth
            {
                Degraded = true,
                WriteFailures = 1,
                LastError = LogStorage.ErrorText(ex),
            });
            return;
        }

        Session? previous = null;
        Exception? startFailure = null;
        lock (_gate)
        {
            if (_disposed) return;
            previous = _session;
            _session = session;
            _sessions.Add(session);
            try { session.Start(); }
            catch (Exception ex)
            {
                startFailure = ex;
                _sessions.Remove(session);
                _session = previous;
                session.MarkStartFailure(ex);
                if (previous is null) _lastHealth = session.Snapshot();
            }

            if (startFailure is null && previous?.RequestEnd("superseded", null) == true)
                _lastEndedRunId = previous.RunId;
        }

        if (startFailure is not null)
            RaiseHealthChanged(session.Snapshot());
        else
            PublishHealth(session);
    }

    /// <summary>兼容旧调用签名；未显式提供配置时保持“默认关闭”。</summary>
    public void Begin(string appRoot, string engineDisplay)
        => Begin(appRoot, new EngineLogMetadata { Engine = engineDisplay ?? string.Empty }, new EngineLoggingConfig(), null);

    public void Write(string line)
    {
        line ??= string.Empty;
        Session? session;
        lock (_gate) session = _session;
        if (session is null) return;

        var level = LogClassify.ClassifyLevel(line);
        var text = $"{LogStorage.FormatTimestamp(DateTimeOffset.Now)} | Seq=- | Level={level} | " +
                   $"[{(level == EngineLogLevel.Error ? "stderr" : "stdout")}] | " +
                   LogStorage.EscapeEngineLine(line);
        session.TryWrite(text, level == EngineLogLevel.Error);
    }

    public void Write(EngineLogEntry entry)
    {
        if (entry is null)
        {
            Write(string.Empty);
            return;
        }

        Session? session;
        lock (_gate) session = _session;
        if (session is null) return;

        var text = $"{LogStorage.FormatTimestamp(entry.At)} | Seq={entry.Seq} | Level={entry.Level} | " +
                   $"[{(entry.Level == EngineLogLevel.Error ? "stderr" : "stdout")}] | " +
                   LogStorage.EscapeEngineLine(entry.Text);
        session.TryWrite(text, entry.Level == EngineLogLevel.Error);
    }

    public void EndRun(string endState, int? exitCode = null)
    {
        Session? session;
        lock (_gate)
        {
            session = _session;
            if (session is null || !session.RequestEnd(endState ?? string.Empty, exitCode)) return;
            _lastEndedRunId = session.RunId;
        }
        PublishHealth(session);
    }

    public IReadOnlyList<string> GetRunFiles(long runId)
    {
        lock (_gate)
            return string.IsNullOrWhiteSpace(_appRoot)
                ? Array.Empty<string>()
                : LogStorage.GetEngineRunFiles(_appRoot, runId);
    }

    /// <summary>
    /// 在当前会话的队列中插入落盘屏障，等待它之前的已入队内容写完并 Flush(true)。
    /// 未打开、已关闭、已熔断或超时均返回 false；不会补写屏障之后的新日志。
    /// </summary>
    public bool Flush(TimeSpan timeout)
    {
        if (timeout < TimeSpan.Zero) return false;
        if (timeout > TimeSpan.FromMilliseconds(int.MaxValue)) timeout = TimeSpan.FromMilliseconds(int.MaxValue);

        Session? session;
        lock (_gate)
        {
            if (_disposed) return false;
            session = _session;
            if (session is null || !session.Accepting || session.Broken) return false;
        }

        var stopwatch = Stopwatch.StartNew();
        var barrier = new FlushBarrier();
        if (!session.Queue.TryAddBarrier(barrier, timeout)) return false;
        var remaining = timeout - stopwatch.Elapsed;
        return remaining > TimeSpan.Zero && barrier.Wait(remaining);
    }

    /// <summary>
    /// 刷新同一 RunId 的全部已登记会话（含被 superseded、已 EndRun 但仍在排空的旧会话）。
    /// 所有入队与等待共享一个截止时间；任一目标超时或熔断返回 false。
    /// </summary>
    public bool FlushRun(long runId, TimeSpan timeout)
    {
        if (timeout < TimeSpan.Zero) return false;
        if (timeout > TimeSpan.FromMilliseconds(int.MaxValue)) timeout = TimeSpan.FromMilliseconds(int.MaxValue);

        List<Session> sessions;
        lock (_gate)
        {
            if (_disposed) return false;
            sessions = _sessions.Where(session => session.RunId == runId).ToList();
        }
        if (sessions.Count == 0) return true;

        var stopwatch = Stopwatch.StartNew();
        var barriers = new List<(Session Session, FlushBarrier Barrier)>();
        var finishing = new List<Session>();
        foreach (var session in sessions)
        {
            if (session.Broken) return false;
            if (session.IsFinished) continue;
            if (!session.Accepting)
            {
                finishing.Add(session);
                continue;
            }

            var barrier = new FlushBarrier();
            var enqueueBudget = timeout - stopwatch.Elapsed;
            if (enqueueBudget <= TimeSpan.Zero) return false;
            if (session.Queue.TryAddBarrier(barrier, enqueueBudget))
            {
                barriers.Add((session, barrier));
                continue;
            }

            // CompleteAdding 与快照之间可能刚好发生 EndRun；转为等待 worker 收尾。
            if (session.Broken) return false;
            if (session.IsFinished) continue;
            if (!session.Accepting) finishing.Add(session);
            else return false;
        }

        foreach (var (_, barrier) in barriers)
        {
            var remaining = timeout - stopwatch.Elapsed;
            if (remaining <= TimeSpan.Zero || !barrier.Wait(remaining)) return false;
        }

        foreach (var session in finishing)
        {
            var remaining = timeout - stopwatch.Elapsed;
            if (remaining <= TimeSpan.Zero || !session.WaitForFinish(remaining)) return false;
            if (session.Broken) return false;
        }

        return true;
    }

    public void Dispose() => Dispose(DefaultDrainTimeout);

    /// <summary>所有已登记会话共用一个截止时间；绝不从非 worker 线程释放队列。</summary>
    public void Dispose(TimeSpan drainTimeout)
    {
        List<Session> sessions;
        lock (_gate)
        {
            _disposed = true;
            if (_session is not null) _lastEndedRunId = _session.RunId;
            sessions = _sessions.ToList();
        }

        foreach (var session in sessions) session.RequestEnd("disposed", null);
        var deadline = CreateDeadline(drainTimeout);
        foreach (var session in sessions) session.Stop(deadline);
    }

    private void ReplaceWithoutSession(string appRoot, LogFileHealth health)
    {
        Session? previous;
        lock (_gate)
        {
            if (_disposed) return;
            _appRoot = appRoot;
            previous = _session;
            _session = null;
            _lastHealth = CopyHealth(health);
            if (previous?.RequestEnd("superseded", null) == true)
                _lastEndedRunId = previous.RunId;
        }
        RaiseHealthChanged(health);
    }

    private void PublishHealth(Session source)
    {
        LogFileHealth health;
        lock (_gate)
        {
            if (!ReferenceEquals(_session, source)) return;
            health = source.Snapshot();
        }
        RaiseHealthChanged(health);
    }

    private void RaiseHealthChanged(LogFileHealth health)
        => _healthEvents.Publish(health, DispatchHealthChanged);

    private void DispatchHealthChanged(LogFileHealth health)
    {
        var handlers = HealthChanged;
        if (handlers is null) return;
        foreach (Action<LogFileHealth> handler in handlers.GetInvocationList())
        {
            try { handler(health); } catch { }
        }
    }

    private void SessionFinished(Session session)
    {
        lock (_gate) _sessions.Remove(session);
        PublishHealth(session);
    }

    private void CleanupFor(Session source)
    {
        var protectedRuns = new HashSet<long>();
        var protectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (_endedRunGate)
        {
            bool restore;
            lock (_gate)
            {
                restore = !_endedRunRestored && _lastEndedRunId is null;
                _endedRunRestored = true;
            }

            if (restore)
            {
                var restored = LogStorage.FindLatestEndedEngineRun(source.AppRoot);
                if (restored is long runId)
                {
                    lock (_gate) _lastEndedRunId ??= runId;
                }
            }

            lock (_gate)
            {
                if (_lastEndedRunId is long endedRun) protectedRuns.Add(endedRun);
                foreach (var active in _sessions)
                {
                    if (active.IsFinished) continue;
                    protectedRuns.Add(active.RunId);
                    protectedPaths.Add(active.Path);
                }
            }
        }
        LogStorage.CleanupEngine(source.AppRoot, source.Options, protectedRuns, protectedPaths);
    }

    internal int ReserveInitialEnginePart(long runId, int diskNextPart)
        => ReserveEnginePart(runId, diskNextPart);

    internal int ReserveNextEnginePart(long runId, int proposedPart)
        => ReserveEnginePart(runId, proposedPart);

    private int ReserveEnginePart(long runId, int proposedPart)
    {
        lock (_gate)
        {
            var last = _lastReservedPart.TryGetValue(runId, out var reserved) ? reserved : -1;
            var part = Math.Max(proposedPart, last + 1);
            if (part is < 0 or > 100_000) throw new IOException("日志分片编号超出上限");
            _lastReservedPart[runId] = part;
            return part;
        }
    }

    internal int RegisteredSessionCountForSelfTest
    {
        get { lock (_gate) return _sessions.Count; }
    }

    private static LogFileHealth CopyHealth(LogFileHealth source) => new()
    {
        Degraded = source.Degraded,
        DroppedLines = source.DroppedLines,
        TruncatedLines = source.TruncatedLines,
        WriteFailures = source.WriteFailures,
        LastError = source.LastError,
    };

    private static DateTime? CreateDeadline(TimeSpan drainTimeout)
    {
        if (drainTimeout == Timeout.InfiniteTimeSpan) return null;
        if (drainTimeout < TimeSpan.Zero) drainTimeout = TimeSpan.Zero;
        if (drainTimeout > TimeSpan.FromDays(365)) drainTimeout = TimeSpan.FromDays(365);
        return DateTime.UtcNow + drainTimeout;
    }

    internal static void RunSelfTest()
    {
        LogStorage.RunSelfTest();
        var root = IO.Path.Combine(IO.Path.GetTempPath(), "llm-logfile-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            RunDisabledSelfTest(root);
            RunOrderSelfTest(root);
            RunSegmentationSelfTest(root);
            RunCleanupSelfTest(root);
            RunPartInheritanceSelfTest(root);
            RunCrossMonthSelfTest(root);
            RunFlushRunSelfTest(root);
            RunFailureSelfTest(root);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static void RunDisabledSelfTest(string root)
    {
        var appRoot = IO.Path.Combine(root, "disabled");
        var log = new LogFile();
        log.Begin(appRoot, Metadata(1), new EngineLoggingConfig { Enabled = false });
        log.Write("must-not-exist");
        log.EndRun("completed", 0);
        log.Dispose();
        Check(log.Path.Length == 0 && !log.IsOpen, "disabled has no session");
        Check(!Directory.Exists(IO.Path.Combine(appRoot, "logs")), "disabled creates no directory");
    }

    private static void RunOrderSelfTest(string root)
    {
        var appRoot = IO.Path.Combine(root, "order");
        var log = new LogFile();
        log.Begin(appRoot, Metadata(100), Enabled());
        for (var i = 0; i < 1000; i++) log.Write("line-" + i);
        Check(log.Flush(TimeSpan.FromSeconds(5)), "active flush succeeds");
        using (var stream = new FileStream(log.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var reader = new StreamReader(stream))
            Check(reader.ReadToEnd().Contains(" | line-999", StringComparison.Ordinal),
                "flush persists queued active lines");
        log.EndRun("completed", 0);
        Check(!log.Flush(TimeSpan.FromSeconds(1)), "closed flush returns false");
        log.Dispose(TimeSpan.FromSeconds(5));

        var files = log.GetRunFiles(100);
        Check(files.Count == 1, "one ordered file");
        var bytes = File.ReadAllBytes(files[0]);
        Check(bytes.Length < 3 || !(bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF), "utf8 no bom");
        var lines = File.ReadAllLines(files[0]);
        Check(lines.Any(line => line.Contains("# RunId=100", StringComparison.Ordinal)), "run header");
        Check(lines.Any(line => line.Contains("# Engine=selftest-engine", StringComparison.Ordinal)), "engine header");
        Check(lines.Any(line => line.Contains("# Model=selftest-model", StringComparison.Ordinal)), "model header");
        Check(lines.Any(line => line.Contains("# Preset=selftest-preset", StringComparison.Ordinal)), "preset header");
        var body = lines.Where(line => line.Contains(" | line-", StringComparison.Ordinal)).ToArray();
        Check(body.Length == 1000, "1000 lines flushed");
        for (var i = 0; i < body.Length; i++)
            Check(body[i].EndsWith(" | line-" + i, StringComparison.Ordinal), "line order " + i);
        Check(lines[^1].Contains("state=completed", StringComparison.Ordinal) &&
              lines[^1].Contains("exitCode=0", StringComparison.Ordinal) &&
              lines[^1].Contains("dropped=0", StringComparison.Ordinal) &&
              lines[^1].Contains("truncated=0", StringComparison.Ordinal) &&
              lines[^1].Contains("writeFailures=0", StringComparison.Ordinal), "end footer");
    }

    private static void RunSegmentationSelfTest(string root)
    {
        var appRoot = IO.Path.Combine(root, "segments");
        var options = Enabled();
        options.MaxFileBytes = 256;
        options.MaxTotalBytes = 8L * 1024 * 1024;
        options.MaxFiles = 2_000;
        var log = new LogFile();
        log.Begin(appRoot, Metadata(200), options);
        for (var i = 0; i < 120; i++) log.Write("seg-" + i + "-" + new string('x', 80));
        log.EndRun("completed", 0);
        log.Dispose(TimeSpan.FromSeconds(5));

        var files = log.GetRunFiles(200);
        Check(files.Count > 10, "file rotation creates segments");
        var parts = files.Select(file =>
        {
            var name = IO.Path.GetFileName(file);
            var marker = "-s";
            var start = name.LastIndexOf(marker, StringComparison.Ordinal) + marker.Length;
            return int.Parse(name[start..^4], CultureInfo.InvariantCulture);
        }).ToArray();
        for (var i = 0; i < parts.Length; i++)
            Check(parts[i] == i, "numeric segment order " + i);

        var body = files.SelectMany(File.ReadAllLines)
                        .Where(line => line.Contains(" | seg-", StringComparison.Ordinal))
                        .ToArray();
        Check(body.Length == 120, "all segment lines flushed");
        for (var i = 0; i < body.Length; i++)
            Check(body[i].Contains(" | seg-" + i + "-", StringComparison.Ordinal), "segment line order " + i);
    }

    private static void RunPartInheritanceSelfTest(string root)
    {
        var appRoot = IO.Path.Combine(root, "part-inheritance");
        var options = Enabled();
        options.MaxFileBytes = 1024 * 1024;
        options.MaxFiles = 100;

        var first = new LogFile();
        first.Begin(appRoot, Metadata(600), options);
        WaitForFile(first.Path);
        first.Write("first-session");
        Check(first.FlushRun(600, TimeSpan.FromSeconds(5)), "flush active run");
        first.EndRun("completed", 0);
        Check(first.FlushRun(600, TimeSpan.FromSeconds(5)), "flush run after end");
        first.Dispose(TimeSpan.FromSeconds(5));

        // 新实例没有内存分片预留，必须从磁盘继承最大 Part+1。
        var second = new LogFile();
        second.Begin(appRoot, Metadata(600), options);
        WaitForFile(second.Path);
        second.Write("second-session");
        second.EndRun("completed", 0);
        Check(second.FlushRun(600, TimeSpan.FromSeconds(5)), "flush inherited run");
        second.Dispose(TimeSpan.FromSeconds(5));

        var files = second.GetRunFiles(600);
        Check(files.Count == 2, "same run sessions inherit parts");
        var parts = files.Select(file =>
        {
            var name = IO.Path.GetFileName(file);
            var marker = "-s";
            var start = name.LastIndexOf(marker, StringComparison.Ordinal) + marker.Length;
            return int.Parse(name[start..^4], CultureInfo.InvariantCulture);
        }).ToArray();
        Check(parts.SequenceEqual(new[] { 0, 1 }), "inherited numeric part order");
        var body = files.SelectMany(File.ReadAllLines)
                        .Where(line => line.Contains("-session", StringComparison.Ordinal))
                        .ToArray();
        Check(body.Length == 2 && body[0].EndsWith("first-session", StringComparison.Ordinal) &&
              body[1].EndsWith("second-session", StringComparison.Ordinal), "session body order");
    }

    private static void RunCrossMonthSelfTest(string root)
    {
        var appRoot = IO.Path.Combine(root, "cross-month");
        var stamp = new DateTime(2026, 11, 30, 23, 59, 59, 900);
        var clockCalls = 0;
        var log = new LogFile(() => Interlocked.Increment(ref clockCalls) == 1 ? stamp : stamp.AddDays(1));
        var options = Enabled();
        options.MaxFileBytes = 256;
        options.MaxTotalBytes = 8L * 1024 * 1024;
        options.MaxFiles = 2_000;
        log.Begin(appRoot, Metadata(610), options);
        for (var i = 0; i < 20; i++) log.Write("month-" + i + "-" + new string('x', 100));
        log.EndRun("completed", 0);
        log.Dispose(TimeSpan.FromSeconds(5));

        var files = log.GetRunFiles(610);
        Check(files.Count > 1, $"cross month creates multiple parts; count={files.Count}; health={log.Health.Degraded}/{log.Health.WriteFailures}/{log.Health.LastError}");
        Check(files.Any(file => file.Contains(IO.Path.Combine("2026", "11"), StringComparison.Ordinal)), "initial month directory");
        Check(files.Any(file => file.Contains(IO.Path.Combine("2026", "12"), StringComparison.Ordinal)), "rotated month directory");
        Check(IO.Path.GetFileName(files[0]).Contains("20261130-235959-900", StringComparison.Ordinal), "initial filename creation time");
        Check(IO.Path.GetFileName(files[^1]).Contains("20261201-235959-900", StringComparison.Ordinal), "rotated filename creation time");
        var parts = files.Select(file =>
        {
            var name = IO.Path.GetFileName(file);
            var marker = "-s";
            var start = name.LastIndexOf(marker, StringComparison.Ordinal) + marker.Length;
            return int.Parse(name[start..^4], CultureInfo.InvariantCulture);
        }).ToArray();
        Check(parts.SequenceEqual(Enumerable.Range(0, parts.Length)), "cross month numeric part order");
    }

    private static void RunFlushRunSelfTest(string root)
    {
        var appRoot = IO.Path.Combine(root, "flush-run");
        var stamp = new DateTime(2026, 11, 27, 12, 0, 0, 123);
        var clockCalls = 0;
        using var rotationEntered = new ManualResetEventSlim(false);
        using var releaseRotation = new ManualResetEventSlim(false);
        var log = new LogFile(() =>
        {
            var call = Interlocked.Increment(ref clockCalls);
            if (call != 2) return stamp;
            rotationEntered.Set();
            if (!releaseRotation.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("selftest rotation gate");
            return stamp;
        });
        var options = Enabled();
        options.MaxFileBytes = 256;
        options.MaxTotalBytes = 8L * 1024 * 1024;
        options.MaxFiles = 2_000;
        try
        {
            log.Begin(appRoot, Metadata(620), options);
            WaitForFile(log.Path);
            for (var i = 0; i < 40; i++) log.Write("old-" + i + "-" + new string('x', 100));
            Check(rotationEntered.Wait(TimeSpan.FromSeconds(5)), "old session reaches rotation gate");

            // 旧 worker 已预留 Part=1 但尚未落盘；新 Session 必须让出该编号并继续排在其后。
            log.Begin(appRoot, Metadata(620), options);
            WaitForFile(log.Path);
            Check(IO.Path.GetFileName(log.Path).EndsWith("-s2.log", StringComparison.Ordinal), "new session inherits reserved part");
            log.Write("new-session");
            log.EndRun("completed", 0);
            Check(log.RegisteredSessionCountForSelfTest >= 2, "ended old session still registered");
            Check(!log.FlushRun(620, TimeSpan.FromMilliseconds(50)), "flush run waits for old session");
            releaseRotation.Set();
            Check(log.FlushRun(620, TimeSpan.FromSeconds(5)), "flush run drains every same-run session");
        }
        finally
        {
            releaseRotation.Set();
            log.Dispose(TimeSpan.FromSeconds(5));
        }

        var files = log.GetRunFiles(620);
        Check(files.Count >= 3, "superseded rotation plus new session");
        var parts = files.Select(file =>
        {
            var name = IO.Path.GetFileName(file);
            var marker = "-s";
            var start = name.LastIndexOf(marker, StringComparison.Ordinal) + marker.Length;
            return int.Parse(name[start..^4], CultureInfo.InvariantCulture);
        }).ToArray();
        Check(parts[0] == 0 && parts.Contains(1) && parts.Contains(2) &&
              parts.Distinct().Count() == parts.Length, "no part reset across live sessions");
        var text = string.Join("\n", files.SelectMany(File.ReadAllLines));
        Check(text.Contains("state=superseded", StringComparison.Ordinal) &&
              text.Contains("state=completed", StringComparison.Ordinal), "all session end footers flushed");
        Check(text.Contains("new-session", StringComparison.Ordinal), "new session body flushed");
    }

    private static void RunCleanupSelfTest(string root)
    {
        var appRoot = IO.Path.Combine(root, "cleanup");
        Directory.CreateDirectory(IO.Path.Combine(appRoot, "logs"));
        var legacy = IO.Path.Combine(appRoot, "logs", "engine-legacy.log");
        File.WriteAllText(legacy, "legacy", new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(legacy, DateTime.UtcNow.AddDays(-10));

        var initial = Enabled();
        initial.MaxFileBytes = 256;
        initial.MaxFiles = 2_000;
        initial.MaxTotalBytes = 8L * 1024 * 1024;
        var log = new LogFile();
        log.Begin(appRoot, Metadata(300), initial);
        for (var i = 0; i < 20; i++) log.Write("protected-" + i + "-" + new string('z', 80));
        log.EndRun("completed", 0);
        Check(log.FlushRun(300, TimeSpan.FromSeconds(5)), "run 300 drained");

        var restrictive = Enabled();
        restrictive.RetentionDays = 1;
        restrictive.MaxFileBytes = 256;
        restrictive.MaxTotalBytes = 256;
        restrictive.MaxFiles = 1;

        // Dispose 是终态；同一实例连续 Begin 才能保留“最近结束 RunId”的保护状态。
        log.Begin(appRoot, Metadata(301), restrictive);
        Check(log.FlushRun(301, TimeSpan.FromSeconds(5)), "run 301 startup cleanup");
        Check(log.GetRunFiles(300).Count > 1, "last ended run protected on new run");
        log.Write("current-301");
        log.EndRun("completed", 0);
        Check(log.FlushRun(301, TimeSpan.FromSeconds(5)), "run 301 drained");

        log.Begin(appRoot, Metadata(302), restrictive);
        Check(log.FlushRun(302, TimeSpan.FromSeconds(5)), "run 302 startup cleanup");
        Check(log.GetRunFiles(301).Count > 0, "previous ended run protected");
        log.Write("current-302");
        log.EndRun("failed", 1);
        Check(log.FlushRun(302, TimeSpan.FromSeconds(5)), "abnormal run 302 drained");
        Check(log.GetRunFiles(302).Count > 1, "active run soft-overflows MaxFiles=1");
        log.Dispose(TimeSpan.FromSeconds(5));

        Check(log.GetRunFiles(300).Count == 0, "old run segments deleted as a group");
        Check(log.GetRunFiles(301).Count == 0, "previous ended run expires after next end");
        Check(log.GetRunFiles(302).Count > 0, "latest abnormal run retained over quota");
        Check(!File.Exists(legacy), "legacy root file cleaned");

        var restarted = new LogFile();
        try
        {
            restarted.Begin(appRoot, Metadata(303), restrictive);
            Check(restarted.FlushRun(303, TimeSpan.FromSeconds(5)), "restored startup cleanup");
            Check(restarted.GetRunFiles(302).Count > 0, "latest abnormal run restored on startup");
            restarted.Write("current-303");
            restarted.EndRun("logging-disabled", 1);
            Check(restarted.FlushRun(303, TimeSpan.FromSeconds(5)), "run 303 drained");
        }
        finally
        {
            restarted.Dispose(TimeSpan.FromSeconds(5));
        }
        Check(restarted.GetRunFiles(302).Count == 0, "restored abnormal expires after next end");
        Check(restarted.GetRunFiles(303).Count > 0, "new latest config-ending retained");
    }

    private static void RunFailureSelfTest(string root)
    {
        var appRoot = IO.Path.Combine(root, "failure");
        var logs = IO.Path.Combine(appRoot, "logs");
        Directory.CreateDirectory(logs);
        // 用文件占住 engine 目录，让 worker 的首次建目录失败并熔断。
        File.WriteAllText(IO.Path.Combine(logs, "engine"), "blocked", new UTF8Encoding(false));
        var log = new LogFile();
        var changes = 0;
        log.HealthChanged += _ => Interlocked.Increment(ref changes);
        log.Begin(appRoot, Metadata(400), Enabled());
        log.Write(new string('x', LogStorage.EngineLineLimitBytes + 10));
        log.Write("dropped-once");
        Check(SpinWait.SpinUntil(() => log.Health is { Degraded: true } &&
                                        log.Health.DroppedLines == 2 &&
                                        log.Health.TruncatedLines == 1 &&
                                        log.Health.WriteFailures > 0,
                                    TimeSpan.FromSeconds(5)),
            "failure health and single drop accounting");
        Check(SpinWait.SpinUntil(() => Volatile.Read(ref changes) > 0, TimeSpan.FromSeconds(5)),
            "health event raised");
        log.EndRun("failed", 1);
        log.Dispose(TimeSpan.FromSeconds(5));
        Check(log.Health.DroppedLines == 2, "drop not double counted");
        Check(log.Health.TruncatedLines == 1, "long line truncated once");
    }

    private static EngineLoggingConfig Enabled() => new() { Enabled = true };

    private static EngineLogMetadata Metadata(long runId) => new()
    {
        RunId = runId,
        Engine = "selftest-engine",
        Model = "selftest-model",
        Preset = "selftest-preset",
    };

    private static void WaitForFile(string path)
        => Check(SpinWait.SpinUntil(() => File.Exists(path), TimeSpan.FromSeconds(5)), "worker opens file");

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("LogFile selftest failed: " + name);
    }

    private sealed class Session
    {
        private readonly object _gate = new();
        private readonly BoundedLogQueue _queue;
        private readonly Thread _worker;
        private string _path;
        private string _runDirectory;
        private DateTime _fileStamp;
        private int _part;
        private long _fileBytes;
        private bool _accepting = true;
        private bool _broken;
        private bool _finished;
        private bool _hasEndState;
        private string _endState = string.Empty;
        private int? _exitCode;
        private long _dropped;
        private long _truncated;
        private long _writeFailures;
        private string? _lastError;

        internal Session(LogFile owner, string appRoot, EngineLogMetadata metadata, EngineLoggingConfig options)
        {
            Owner = owner;
            AppRoot = appRoot;
            Metadata = metadata;
            Options = options;
            RunId = metadata.RunId;
            StartedAt = DateTimeOffset.Now;
            _part = Owner.ReserveInitialEnginePart(RunId, LogStorage.GetNextEnginePart(appRoot, RunId));
            _fileStamp = Owner._partClock();
            _runDirectory = LogStorage.MonthlyDirectory(appRoot, software: false, _fileStamp);
            _path = LogStorage.BuildEnginePath(_runDirectory, _fileStamp, RunId, _part);
            _queue = new BoundedLogQueue(QueueCapacity, QueueStringBytes);
            _worker = new Thread(() => WriteLoop(this))
            {
                IsBackground = true,
                Name = "engine-log-file",
            };
        }

        internal LogFile Owner { get; }
        internal string AppRoot { get; }
        internal EngineLogMetadata Metadata { get; }
        internal EngineLoggingConfig Options { get; }
        internal long RunId { get; }
        internal DateTimeOffset StartedAt { get; }
        internal DateTime FileStamp { get { lock (_gate) return _fileStamp; } }
        internal string RunDirectory => Volatile.Read(ref _runDirectory);
        internal string Path => Volatile.Read(ref _path);
        internal BoundedLogQueue Queue => _queue;
        internal int Part { get { lock (_gate) return _part; } }
        internal long FileBytes { get { lock (_gate) return _fileBytes; } }
        internal bool Accepting { get { lock (_gate) return _accepting; } }
        internal bool Broken { get { lock (_gate) return _broken; } }
        internal bool IsFinished { get { lock (_gate) return _finished; } }
        internal bool HasEndState { get { lock (_gate) return _hasEndState; } }

        internal void Start() => _worker.Start();

        internal void TryWrite(string line, bool flushImmediately)
        {
            var text = LogStorage.TruncateUtf8(line, LogStorage.EngineLineLimitBytes, out var truncated);
            var changed = false;
            lock (_gate)
            {
                if (!_accepting) return;
                if (truncated)
                {
                    _truncated++;
                    changed = true;
                }
                if (_broken || !_queue.TryAdd(text, flushImmediately))
                {
                    _dropped++;
                    changed = true;
                }
            }
            if (changed) Owner.PublishHealth(this);
        }

        internal bool RequestEnd(string endState, int? exitCode)
        {
            lock (_gate)
            {
                if (!_accepting) return false;
                _accepting = false;
                _hasEndState = true;
                _endState = endState ?? string.Empty;
                _exitCode = exitCode;
                _queue.Complete();
                return true;
            }
        }

        internal LogFileHealth Snapshot()
        {
            lock (_gate)
                return new LogFileHealth
                {
                    Degraded = _broken,
                    DroppedLines = _dropped,
                    TruncatedLines = _truncated,
                    WriteFailures = _writeFailures,
                    LastError = _lastError,
                };
        }

        internal void Fail(Exception exception)
        {
            lock (_gate)
            {
                if (_broken) return;
                _broken = true;
                _writeFailures++;
                _lastError = LogStorage.ErrorText(exception);
            }
            Owner.PublishHealth(this);
        }

        internal void DiscardedQueued()
        {
            lock (_gate) _dropped++;
            Owner.PublishHealth(this);
        }

        internal void MarkStartFailure(Exception exception)
        {
            lock (_gate)
            {
                _accepting = false;
                _broken = true;
                _finished = true;
                _writeFailures++;
                _lastError = LogStorage.ErrorText(exception);
                _queue.Dispose();
            }
        }

        internal void FinishWorker()
        {
            lock (_gate)
            {
                _accepting = false;
                _finished = true;
                _queue.Dispose();
            }
        }

        internal void Stop(DateTime? deadline)
        {
            RequestEnd("disposed", null);
            if (ReferenceEquals(Thread.CurrentThread, _worker)) return;
            try
            {
                if (deadline is null)
                {
                    _worker.Join();
                    return;
                }

                while (DateTime.UtcNow < deadline.Value)
                {
                    var remaining = deadline.Value - DateTime.UtcNow;
                    var waitMs = (int)Math.Min(int.MaxValue, Math.Max(1, remaining.TotalMilliseconds));
                    if (_worker.Join(waitMs)) return;
                }
            }
            catch (ThreadStateException) { }
        }

        internal bool WaitForFinish(TimeSpan timeout)
        {
            if (ReferenceEquals(Thread.CurrentThread, _worker)) return IsFinished && !Broken;
            if (timeout <= TimeSpan.Zero) return IsFinished && !Broken;
            if (timeout > TimeSpan.FromMilliseconds(int.MaxValue)) timeout = TimeSpan.FromMilliseconds(int.MaxValue);
            try { return _worker.Join(timeout) && !Broken; }
            catch (ThreadStateException) { return false; }
        }

        private void SetPath(string path) => Volatile.Write(ref _path, path);

        private void NextPart()
        {
            var proposed = Part + 1;
            var part = Owner.ReserveNextEnginePart(RunId, proposed);
            var stamp = Owner._partClock();
            lock (_gate)
            {
                _part = part;
                _fileStamp = stamp;
                Volatile.Write(ref _runDirectory, LogStorage.MonthlyDirectory(AppRoot, software: false, stamp));
            }
        }

        private void AddFileBytes(int bytes)
        {
            lock (_gate) _fileBytes += bytes;
        }

        private bool NeedsRotation(string line)
        {
            var bytes = LogStorage.Utf8LineBytes(line);
            lock (_gate)
                return _fileBytes > 0 &&
                       (_fileBytes > Options.MaxFileBytes || bytes > Options.MaxFileBytes - _fileBytes);
        }

        private string EndFooter()
        {
            var health = Snapshot();
            var exitCode = _exitCode?.ToString(CultureInfo.InvariantCulture) ?? "null";
            return $"# EndRun time={LogStorage.FormatTimestamp(DateTimeOffset.Now)} " +
                   $"state={LogStorage.LimitField(LogStorage.EscapeField(_endState), 256)} " +
                   $"exitCode={exitCode} dropped={health.DroppedLines} " +
                   $"truncated={health.TruncatedLines} writeFailures={health.WriteFailures}";
        }

        private static void WriteLoop(Session session)
        {
            StreamWriter? writer = null;
            try
            {
                try
                {
                    Directory.CreateDirectory(session.RunDirectory);
                    writer = OpenWriter(session);
                    WriteHeader(writer, session);
                    session.Owner.CleanupFor(session);
                }
                catch (Exception ex)
                {
                    session.Fail(ex);
                    DisposeWriter(ref writer, session);
                }

                var broken = session.Broken;
                var lastFlush = Environment.TickCount64;
                while (true)
                {
                    if (session.Queue.TryTake(out var item, broken ? 100 : LogStorage.FlushIntervalMs / 2))
                    {
                        if (item.Barrier is not null)
                        {
                            if (broken || session.Broken)
                            {
                                item.Barrier.Complete(false);
                            }
                            else
                            {
                                try
                                {
                                    writer!.Flush();
                                    ((FileStream)writer.BaseStream).Flush(true);
                                    item.Barrier.Complete(true);
                                }
                                catch (Exception ex)
                                {
                                    session.Fail(ex);
                                    item.Barrier.Complete(false);
                                    broken = true;
                                }
                            }
                            lastFlush = Environment.TickCount64;
                            continue;
                        }

                        if (broken || session.Broken)
                        {
                            session.DiscardedQueued();
                            continue;
                        }

                        try
                        {
                            if (session.NeedsRotation(item.Text)) Rotate(ref writer, session);
                            if (session.Broken) throw new IOException("日志会话已熔断");
                            writer!.WriteLine(item.Text);
                            session.AddFileBytes(LogStorage.Utf8LineBytes(item.Text));
                        }
                        catch (Exception ex)
                        {
                            session.Fail(ex);
                            session.DiscardedQueued();
                            DisposeWriter(ref writer, session);
                            broken = true;
                        }

                        if (!broken && (item.FlushImmediately ||
                                        Environment.TickCount64 - lastFlush >= LogStorage.FlushIntervalMs))
                        {
                            try { writer!.Flush(); }
                            catch (Exception ex) { session.Fail(ex); broken = true; }
                            lastFlush = Environment.TickCount64;
                        }
                    }
                    else
                    {
                        if (session.Queue.IsCompleted) break;
                        if (!broken && Environment.TickCount64 - lastFlush >= LogStorage.FlushIntervalMs)
                        {
                            try { writer!.Flush(); }
                            catch (Exception ex) { session.Fail(ex); broken = true; }
                            lastFlush = Environment.TickCount64;
                        }
                    }
                }

                if (!broken && !session.Broken && session.HasEndState)
                {
                    try
                    {
                        var footer = session.EndFooter();
                        if (session.NeedsRotation(footer)) Rotate(ref writer, session);
                        if (session.Broken) throw new IOException("日志会话已熔断");
                        writer!.WriteLine(footer);
                        session.AddFileBytes(LogStorage.Utf8LineBytes(footer));
                        writer.Flush();
                        ((FileStream)writer.BaseStream).Flush(true);
                    }
                    catch (Exception ex) { session.Fail(ex); }
                }
            }
            catch (Exception ex) { session.Fail(ex); }
            finally
            {
                DisposeWriter(ref writer, session);
                session.FinishWorker();
                session.Owner.SessionFinished(session);
                session.Owner.CleanupFor(session);
            }
        }

        private static StreamWriter OpenWriter(Session session)
        {
            while (true)
            {
                Directory.CreateDirectory(session.RunDirectory);
                var path = LogStorage.BuildEnginePath(session.RunDirectory, session.FileStamp, session.RunId, session.Part);
                try
                {
                    var stream = new FileStream(
                        path,
                        FileMode.CreateNew,
                        FileAccess.Write,
                        FileShare.Read,
                        LogStorage.FileBufferBytes,
                        FileOptions.SequentialScan);
                    session.SetPath(path);
                    return new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                }
                catch (IOException) when (File.Exists(path))
                {
                    session.NextPart();
                    if (session.Part > 100_000) throw new IOException("日志分片编号超出上限");
                }
            }
        }

        private static void WriteHeader(StreamWriter writer, Session session)
        {
            WriteLine(writer, session, $"# RunId={session.RunId}");
            WriteLine(writer, session, $"# Engine={LogStorage.LimitField(LogStorage.EscapeField(session.Metadata.Engine), 4096)}");
            WriteLine(writer, session, $"# Model={LogStorage.LimitField(LogStorage.EscapeField(session.Metadata.Model), 4096)}");
            WriteLine(writer, session, $"# Preset={LogStorage.LimitField(LogStorage.EscapeField(session.Metadata.Preset), 4096)}");
            WriteLine(writer, session, $"# Time={LogStorage.FormatTimestamp(session.StartedAt)}");
            WriteLine(writer, session, $"# Part={session.Part} PID={Environment.ProcessId}");
        }

        private static void WriteLine(StreamWriter writer, Session session, string line)
        {
            writer.WriteLine(line);
            session.AddFileBytes(LogStorage.Utf8LineBytes(line));
        }

        private static void Rotate(ref StreamWriter? writer, Session session)
        {
            DisposeWriter(ref writer, session);
            if (session.Broken) throw new IOException("日志会话已熔断");
            session.NextPart();
            writer = OpenWriter(session);
            WriteHeader(writer, session);
            session.Owner.CleanupFor(session);
        }

        private static void DisposeWriter(ref StreamWriter? writer, Session session)
        {
            var current = writer;
            writer = null;
            if (current is null) return;
            try { current.Dispose(); }
            catch (Exception ex) { session.Fail(ex); }
        }
    }
}
