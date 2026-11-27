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
    private readonly object _normalRunGate = new();
    private readonly HashSet<Session> _sessions = new();
    private readonly HealthEventDispatcher _healthEvents = new();
    private Session? _session;
    private long? _lastNormalRunId;
    private bool _normalRunRestored;
    private string _appRoot = string.Empty;
    private LogFileHealth _lastHealth = new();
    private bool _disposed;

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
    public void Begin(string appRoot, EngineLogMetadata metadata, EngineLoggingConfig options)
    {
        var normalized = (options ?? new EngineLoggingConfig()).Clone();
        normalized.Normalize();
        appRoot ??= string.Empty;

        lock (_gate)
        {
            _appRoot = appRoot;
            if (_disposed) return;
        }

        if (!normalized.Enabled)
        {
            ReplaceWithoutSession(appRoot, new LogFileHealth());
            return;
        }

        if (string.IsNullOrWhiteSpace(appRoot))
        {
            ReplaceWithoutSession(appRoot, new LogFileHealth
            {
                Degraded = true,
                WriteFailures = 1,
                LastError = "AppRoot 为空",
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
            session = new Session(this, appRoot, snapshot, normalized);
        }
        catch (Exception ex)
        {
            ReplaceWithoutSession(appRoot, new LogFileHealth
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

            if (startFailure is null)
                previous?.RequestEnd("superseded", null);
        }

        if (startFailure is not null)
            RaiseHealthChanged(session.Snapshot());
        else
            PublishHealth(session);
    }

    /// <summary>兼容旧调用签名；未显式提供配置时保持“默认关闭”。</summary>
    public void Begin(string appRoot, string engineDisplay)
        => Begin(appRoot, new EngineLogMetadata { Engine = engineDisplay ?? string.Empty }, new EngineLoggingConfig());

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
        var normal = false;
        lock (_gate)
        {
            session = _session;
            if (session is null || !session.RequestEnd(endState ?? string.Empty, exitCode)) return;
            normal = IsNormalEndState(endState, exitCode);
            if (normal) _lastNormalRunId = session.RunId;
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

    public void Dispose() => Dispose(DefaultDrainTimeout);

    /// <summary>所有已登记会话共用一个截止时间；绝不从非 worker 线程释放队列。</summary>
    public void Dispose(TimeSpan drainTimeout)
    {
        List<Session> sessions;
        lock (_gate)
        {
            _disposed = true;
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
            previous?.RequestEnd("superseded", null);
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
        lock (_normalRunGate)
        {
            bool restore;
            lock (_gate)
            {
                restore = !_normalRunRestored && _lastNormalRunId is null;
                _normalRunRestored = true;
            }

            if (restore)
            {
                var restored = LogStorage.FindLatestNormalEngineRun(source.AppRoot);
                if (restored is long runId)
                {
                    lock (_gate) _lastNormalRunId ??= runId;
                }
            }

            lock (_gate)
            {
                if (_lastNormalRunId is long normalRun) protectedRuns.Add(normalRun);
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

    private static LogFileHealth CopyHealth(LogFileHealth source) => new()
    {
        Degraded = source.Degraded,
        DroppedLines = source.DroppedLines,
        TruncatedLines = source.TruncatedLines,
        WriteFailures = source.WriteFailures,
        LastError = source.LastError,
    };

    private static bool IsNormalEndState(string? endState, int? exitCode)
        => LogStorage.IsNormalEndState(endState, exitCode);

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

        var restrictive = Enabled();
        restrictive.RetentionDays = 1;
        restrictive.MaxFileBytes = 256;
        restrictive.MaxTotalBytes = 256;
        restrictive.MaxFiles = 1;

        // Dispose 是终态；同一实例连续 Begin 才能保留“最近正常完成 RunId”的保护状态。
        log.Begin(appRoot, Metadata(301), restrictive);
        WaitForFile(log.Path);
        Thread.Sleep(150);
        Check(log.GetRunFiles(300).Count > 1, "last normal run protected on new run");
        log.Write("current-301");
        log.EndRun("completed", 0);

        log.Begin(appRoot, Metadata(302), restrictive);
        WaitForFile(log.Path);
        Thread.Sleep(150);
        Check(log.GetRunFiles(301).Count > 0, "previous normal run protected");
        log.Write("current-302");
        log.EndRun("completed", 0);
        log.Dispose(TimeSpan.FromSeconds(5));

        Check(log.GetRunFiles(300).Count == 0, "old run segments deleted as a group");
        Check(log.GetRunFiles(301).Count == 0, "previous normal run expires after next normal");
        Check(log.GetRunFiles(302).Count > 0, "latest normal run retained over quota");
        Check(!File.Exists(legacy), "legacy root file cleaned");

        var restarted = new LogFile();
        try
        {
            restarted.Begin(appRoot, Metadata(303), restrictive);
            WaitForFile(restarted.Path);
            Thread.Sleep(150);
            Check(restarted.GetRunFiles(302).Count > 0, "latest normal run restored on startup");
            restarted.Write("current-303");
            restarted.EndRun("completed", 0);
        }
        finally
        {
            restarted.Dispose(TimeSpan.FromSeconds(5));
        }
        Check(restarted.GetRunFiles(302).Count == 0, "restored normal expires after next normal");
        Check(restarted.GetRunFiles(303).Count > 0, "new latest normal retained");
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
            FileStamp = DateTime.Now;
            RunDirectory = LogStorage.MonthlyDirectory(appRoot, software: false, FileStamp);
            _path = LogStorage.BuildEnginePath(RunDirectory, FileStamp, RunId, 0);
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
        internal DateTime FileStamp { get; }
        internal string RunDirectory { get; }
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

        private void SetPath(string path) => Volatile.Write(ref _path, path);

        private void NextPart()
        {
            lock (_gate) _part++;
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
