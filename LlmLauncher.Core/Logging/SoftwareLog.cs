using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using IO = System.IO;

namespace LlmLauncher.Core;

/// <summary>
/// 软件事件日志。独立于引擎日志队列，按天或大小滚动；字段统一转义控制字符，调用方负责隐私边界。
/// </summary>
public sealed class SoftwareLog : IDisposable
{
    private const int QueueCapacity = 2_048;
    private const long QueueStringBytes = 2L * 1024 * 1024;
    private static readonly TimeSpan DefaultDrainTimeout = TimeSpan.FromSeconds(3);

    private readonly object _gate = new();
    private readonly HashSet<Session> _sessions = new();
    private readonly HealthEventDispatcher _healthEvents = new();
    private Session? _session;
    private LogFileHealth _lastHealth = new();
    private bool _disposed;

    public LogFileHealth Health
    {
        get
        {
            lock (_gate)
                return _session?.Snapshot() ?? CopyHealth(_lastHealth);
        }
    }

    public event Action<LogFileHealth>? HealthChanged;

    public void Configure(string appRoot, SoftwareLoggingConfig options, string? folder = null)
    {
        var normalized = (options ?? new SoftwareLoggingConfig()).Clone();
        normalized.Normalize();
        var logsRoot = LogStorage.ResolveLogsRoot(appRoot, folder);
        lock (_gate)
        {
            if (_disposed) return;
        }

        if (!normalized.Enabled)
        {
            ReplaceWithoutSession(new LogFileHealth());
            return;
        }

        if (string.IsNullOrWhiteSpace(logsRoot))
        {
            ReplaceWithoutSession(new LogFileHealth
            {
                Degraded = true,
                WriteFailures = 1,
                LastError = "日志根目录为空",
            });
            return;
        }

        Session session;
        try { session = new Session(this, logsRoot, normalized); }
        catch (Exception ex)
        {
            ReplaceWithoutSession(new LogFileHealth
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
            if (startFailure is null) previous?.RequestEnd("superseded");
        }

        if (startFailure is not null) RaiseHealthChanged(session.Snapshot());
        else PublishHealth(session);
    }

    public void Write(string level, string eventName, string message, long? runId = null)
    {
        Session? session;
        lock (_gate) session = _session;
        if (session is null) return;

        level ??= string.Empty;
        eventName ??= string.Empty;
        message ??= string.Empty;
        var runText = runId?.ToString(CultureInfo.InvariantCulture) ?? "-";
        var text = $"{LogStorage.FormatTimestamp(DateTimeOffset.Now)} | Level={LogStorage.EscapeField(level)} | " +
                   $"Event={LogStorage.EscapeField(eventName)} | RunId={runText} | " +
                   $"Message={LogStorage.EscapeField(message)}";
        var flushImmediately = level.Equals("error", StringComparison.OrdinalIgnoreCase) ||
                               level.Equals("fatal", StringComparison.OrdinalIgnoreCase);
        session.TryWrite(text, flushImmediately);
    }

    public void Dispose() => Dispose(DefaultDrainTimeout);

    public void Dispose(TimeSpan drainTimeout)
    {
        List<Session> sessions;
        lock (_gate)
        {
            _disposed = true;
            sessions = _sessions.ToList();
        }
        foreach (var session in sessions) session.RequestEnd("disposed");
        var deadline = CreateDeadline(drainTimeout);
        foreach (var session in sessions) session.Stop(deadline);
    }

    private void ReplaceWithoutSession(LogFileHealth health)
    {
        Session? previous;
        lock (_gate)
        {
            if (_disposed) return;
            previous = _session;
            _session = null;
            _lastHealth = CopyHealth(health);
            previous?.RequestEnd("superseded");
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
        var protectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            foreach (var active in _sessions)
            {
                if (active.IsFinished) continue;
                foreach (var path in active.WrittenPaths)
                    protectedPaths.Add(path);
            }
        }
        LogStorage.CleanupSoftware(source.AppRoot, source.Options, protectedPaths);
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
        var root = IO.Path.Combine(Path.GetTempPath(), "llm-softwarelog-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            RunDisabledSelfTest(root);
            RunWriteAndRotationSelfTest(root);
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
        using var log = new SoftwareLog();
        log.Configure(appRoot, new SoftwareLoggingConfig { Enabled = false });
        log.Write("Info", "disabled", "must-not-exist");
        log.Dispose();
        Check(!Directory.Exists(IO.Path.Combine(appRoot, "logs")), "disabled creates no directory");
        Check(log.Health is { Degraded: false, DroppedLines: 0 }, "disabled health clean");
    }

    private static void RunWriteAndRotationSelfTest(string root)
    {
        var appRoot = IO.Path.Combine(root, "rotation");
        var options = new SoftwareLoggingConfig
        {
            Enabled = true,
            MaxFileBytes = 512,
            MaxTotalBytes = 8L * 1024 * 1024,
            MaxFiles = 2_000,
        };
        using var log = new SoftwareLog();
        log.Configure(appRoot, options);
        for (var i = 0; i < 200; i++) log.Write("Info", "ordered", "soft-" + i + "-" + new string('x', 40), 77);
        log.Write("Error", "injection", "a\r\nb\tc\u0001\\n", null);
        log.Dispose(TimeSpan.FromSeconds(5));

        var files = GetFiles(appRoot);
        Check(files.Length > 2, "software size rotation");
        Check(files.All(file => IO.Path.GetFileName(file).StartsWith("software-", StringComparison.Ordinal)),
            "software file name");
        Check(files.All(file =>
        {
            var bytes = File.ReadAllBytes(file);
            return bytes.Length < 3 || !(bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        }), "software utf8 no bom");

        var lines = files.SelectMany(File.ReadAllLines).ToArray();
        var body = lines.Where(line => line.Contains(" | Level=", StringComparison.Ordinal)).ToArray();
        Check(body.Length == 201, "software lines flushed");
        for (var i = 0; i < 200; i++)
            Check(body[i].Contains("Event=ordered", StringComparison.Ordinal) &&
                  body[i].Contains("RunId=77", StringComparison.Ordinal) &&
                  body[i].Contains("Message=soft-" + i + "-", StringComparison.Ordinal),
                "software line order " + i);
        Check(body[^1].Contains("Level=Error", StringComparison.Ordinal) &&
              body[^1].Contains("Message=a\\r\\nb\\tc\\u0001\\\\n", StringComparison.Ordinal),
            "software fields escaped");
        Check(lines[^1].Contains("state=disposed", StringComparison.Ordinal) &&
              lines[^1].Contains("dropped=0", StringComparison.Ordinal),
            "software end footer");
    }

    private static void RunCleanupSelfTest(string root)
    {
        var appRoot = IO.Path.Combine(root, "cleanup");
        var now = DateTime.Now;
        var logsRoot = LogStorage.ResolveLogsRoot(appRoot, null);
        var directory = LogStorage.MonthlyDirectory(logsRoot, software: true, now);
        Directory.CreateDirectory(directory);
        var old = LogStorage.BuildSoftwarePath(directory, now.AddDays(-10), 0);
        File.WriteAllText(old, "old", new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-10));

        using var log = new SoftwareLog();
        log.Configure(appRoot, new SoftwareLoggingConfig
        {
            Enabled = true,
            RetentionDays = 1,
            MaxFileBytes = 8L * 1024 * 1024,
            MaxTotalBytes = 8L * 1024 * 1024,
            MaxFiles = 1,
        });
        log.Write("Info", "cleanup", "current");
        log.Dispose(TimeSpan.FromSeconds(5));
        Check(!File.Exists(old), "expired software file cleaned");
        Check(GetFiles(appRoot).Length == 1, "current software file retained");
    }

    private static void RunFailureSelfTest(string root)
    {
        var appRoot = IO.Path.Combine(root, "failure");
        var logs = IO.Path.Combine(appRoot, "logs");
        Directory.CreateDirectory(logs);
        File.WriteAllText(IO.Path.Combine(logs, "software"), "blocked", new UTF8Encoding(false));
        using var log = new SoftwareLog();
        var changes = 0;
        log.HealthChanged += _ => Interlocked.Increment(ref changes);
        log.Configure(appRoot, new SoftwareLoggingConfig { Enabled = true });
        log.Write("Info", "failure", "first");
        log.Write("Info", "failure", "second");
        Check(SpinWait.SpinUntil(() => log.Health is { Degraded: true, WriteFailures: > 0, DroppedLines: 2 },
                                    TimeSpan.FromSeconds(5)),
            "software failure health");
        Check(SpinWait.SpinUntil(() => Volatile.Read(ref changes) > 0, TimeSpan.FromSeconds(5)),
            "software health event raised");
        log.Dispose(TimeSpan.FromSeconds(5));
        Check(log.Health.DroppedLines == 2, "software drop not double counted");
    }

    private static string[] GetFiles(string appRoot)
    {
        var directory = IO.Path.Combine(appRoot, "logs", "software");
        return Directory.Exists(directory)
            ? Directory.GetFiles(directory, "software-*.log", SearchOption.AllDirectories)
                       .OrderBy(file => ParsePart(file))
                       .ThenBy(file => file, StringComparer.OrdinalIgnoreCase).ToArray()
            : Array.Empty<string>();
    }

    private static int ParsePart(string path)
    {
        var name = IO.Path.GetFileName(path);
        var marker = "-s";
        var start = name.LastIndexOf(marker, StringComparison.Ordinal) + marker.Length;
        return int.TryParse(name[start..^4], NumberStyles.None, CultureInfo.InvariantCulture, out var part) ? part : 0;
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("SoftwareLog selftest failed: " + name);
    }

    private sealed class Session
    {
        private readonly object _gate = new();
        private readonly BoundedLogQueue _queue;
        private readonly Thread _worker;
        private readonly HashSet<string> _writtenPaths = new(StringComparer.OrdinalIgnoreCase);
        private string _directory;
        private string _path;
        private DateTime _fileStamp;
        private DateTime _serviceDate;
        private int _part;
        private long _fileBytes;
        private bool _accepting = true;
        private bool _broken;
        private bool _finished;
        private bool _hasEndState;
        private string _endState = string.Empty;
        private long _dropped;
        private long _writeFailures;
        private string? _lastError;

        internal Session(SoftwareLog owner, string appRoot, SoftwareLoggingConfig options)
        {
            Owner = owner;
            AppRoot = appRoot;
            Options = options;
            StartedAt = DateTimeOffset.Now;
            _serviceDate = DateTime.Now.Date;
            _fileStamp = DateTime.Now;
            _directory = LogStorage.MonthlyDirectory(appRoot, software: true, _fileStamp);
            _path = LogStorage.BuildSoftwarePath(_directory, _fileStamp, 0);
            _writtenPaths.Add(_path);
            _queue = new BoundedLogQueue(QueueCapacity, QueueStringBytes);
            _worker = new Thread(() => WriteLoop(this))
            {
                IsBackground = true,
                Name = "software-log-file",
            };
        }

        internal SoftwareLog Owner { get; }
        internal string AppRoot { get; }
        internal SoftwareLoggingConfig Options { get; }
        internal DateTimeOffset StartedAt { get; }
        internal string CurrentPath => Volatile.Read(ref _path);
        internal IReadOnlyCollection<string> WrittenPaths
        {
            get { lock (_gate) return _writtenPaths.ToArray(); }
        }
        internal BoundedLogQueue Queue => _queue;
        internal bool Broken { get { lock (_gate) return _broken; } }
        internal bool IsFinished { get { lock (_gate) return _finished; } }
        internal bool HasEndState { get { lock (_gate) return _hasEndState; } }

        internal void Start() => _worker.Start();

        internal void TryWrite(string line, bool flushImmediately)
        {
            var changed = false;
            lock (_gate)
            {
                if (!_accepting) return;
                if (_broken || !_queue.TryAdd(line, flushImmediately))
                {
                    _dropped++;
                    changed = true;
                }
            }
            if (changed) Owner.PublishHealth(this);
        }

        internal bool RequestEnd(string endState)
        {
            lock (_gate)
            {
                if (!_accepting) return false;
                _accepting = false;
                _hasEndState = true;
                _endState = endState ?? string.Empty;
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
                    TruncatedLines = 0,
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
            RequestEnd("disposed");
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

        private void SetPath(string path)
        {
            _path = path;
            Volatile.Write(ref _path, path);
            lock (_gate) _writtenPaths.Add(path);
        }

        private void NextPart() => _part++;

        private void AddFileBytes(int bytes) => _fileBytes += bytes;

        private bool NeedsRotation(string line)
        {
            var bytes = LogStorage.Utf8LineBytes(line);
            return _fileBytes > 0 &&
                   (_fileBytes > Options.MaxFileBytes || bytes > Options.MaxFileBytes - _fileBytes);
        }

        private bool NeedsDayRollover() => DateTime.Now.Date != _serviceDate;

        private string EndFooter()
        {
            var health = Snapshot();
            return $"# EndRun time={LogStorage.FormatTimestamp(DateTimeOffset.Now)} " +
                   $"state={LogStorage.LimitField(LogStorage.EscapeField(_endState), 256)} " +
                   $"dropped={health.DroppedLines} truncated=0 writeFailures={health.WriteFailures}";
        }

        private static void WriteLoop(Session session)
        {
            StreamWriter? writer = null;
            try
            {
                try
                {
                    Directory.CreateDirectory(session._directory);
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
                        if (broken || session.Broken)
                        {
                            session.DiscardedQueued();
                            continue;
                        }

                        try
                        {
                            if (session.NeedsDayRollover()) RollDay(ref writer, session);
                            if (session.NeedsRotation(item.Text)) Rotate(ref writer, session);
                            if (session.Broken) throw new IOException("软件日志会话已熔断");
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
                        if (session.NeedsDayRollover()) RollDay(ref writer, session);
                        var footer = session.EndFooter();
                        if (session.NeedsRotation(footer)) Rotate(ref writer, session);
                        if (session.Broken) throw new IOException("软件日志会话已熔断");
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
                var path = LogStorage.BuildSoftwarePath(session._directory, session._fileStamp, session._part);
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
                    if (session._part > 100_000) throw new IOException("软件日志分片编号超出上限");
                }
            }
        }

        private static void WriteHeader(StreamWriter writer, Session session)
        {
            WriteLine(writer, session, "# Software log");
            WriteLine(writer, session, $"# Time={LogStorage.FormatTimestamp(session.StartedAt)}");
            WriteLine(writer, session, $"# Part={session._part} PID={Environment.ProcessId}");
        }

        private static void WriteLine(StreamWriter writer, Session session, string line)
        {
            writer.WriteLine(line);
            session.AddFileBytes(LogStorage.Utf8LineBytes(line));
        }

        private static void Rotate(ref StreamWriter? writer, Session session)
        {
            DisposeWriter(ref writer, session);
            if (session.Broken) throw new IOException("软件日志会话已熔断");
            session.NextPart();
            writer = OpenWriter(session);
            WriteHeader(writer, session);
            session.Owner.CleanupFor(session);
        }

        private static void RollDay(ref StreamWriter? writer, Session session)
        {
            DisposeWriter(ref writer, session);
            if (session.Broken) throw new IOException("软件日志会话已熔断");
            var now = DateTime.Now;
            session._serviceDate = now.Date;
            session._fileStamp = now;
            session._directory = LogStorage.MonthlyDirectory(session.AppRoot, software: true, now);
            session._part = 0;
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
