using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace LlmLauncher.Core;

/// <summary>把引擎输出落盘。UI 只有 2000 行窗口，且可被「清空」；
/// 文件 sink 独立于 UI，用单个有界后台队列保留完整副本。
///
/// 一次引擎启动 = 一个 engine-*.log，只保留最近 KeepFiles 个。
/// 生产者只做 TryAdd；目录、文件、清理和 Flush 都在 worker 内完成。</summary>
public sealed class LogFile : IDisposable
{
    private const int KeepFiles = 10;
    private const int QueueCapacity = 16384;
    private const int FileBufferBytes = 64 * 1024;
    private const int FlushIntervalMs = 1000;

    private readonly object _gate = new();
    private Session? _session;
    private long _dropped;

    /// <summary>当前会话路径。Begin 成功后立即可读，不代表文件已在磁盘创建。</summary>
    public string Path
    {
        get { lock (_gate) return _session?.Path ?? string.Empty; }
    }

    /// <summary>当前会话因队列满而丢弃的行数。</summary>
    public long DroppedLines
    {
        get { lock (_gate) return _session?.Dropped ?? Interlocked.Read(ref _dropped); }
    }

    /// <summary>建立新会话。只做路径计算与队列启动，不执行磁盘 IO。</summary>
    public void Begin(string appRoot, string engineDisplay)
    {
        var dir = System.IO.Path.Combine(appRoot, "logs");
        var path = System.IO.Path.Combine(dir, $"engine-{DateTime.Now:yyyyMMdd-HHmmss-fff}.log");
        var session = new Session(dir, path, engineDisplay);
        Session? previous;
        lock (_gate)
        {
            previous = _session;
            _session = session;
            Interlocked.Exchange(ref _dropped, 0);
            try { session.Start(); }
            catch
            {
                _session = null;
                session.Stop(wait: false);
            }
        }
        previous?.Stop(wait: false);
    }

    /// <summary>生产线程调用。队列满时丢弃当前行，绝不阻塞。</summary>
    public void Write(string line)
    {
        Session? session;
        lock (_gate) session = _session;
        if (session is null || !session.TryWrite(line))
            Interlocked.Increment(ref _dropped);
    }

    private static void WriteLoop(Session session)
    {
        StreamWriter? writer = null;
        try
        {
            Directory.CreateDirectory(session.Directory);
            // IR-08：64 KB 文件缓冲 + 每秒 flush —— 不再每行一次系统调用；
            // 停止/退出时 Dispose 兜底，掉行计数照旧。
            var stream = new FileStream(session.Path, FileMode.Create, FileAccess.Write,
                                        FileShare.Read, FileBufferBytes);
            writer = new StreamWriter(stream, new UTF8Encoding(false));
            writer.WriteLine($"# {DateTime.Now:yyyy-MM-dd HH:mm:ss} · {session.EngineDisplay}");
            TrimOld(session.Directory);

            var lastFlush = Environment.TickCount64;
            while (true)
            {
                if (session.Queue.TryTake(out var line, FlushIntervalMs / 2))
                {
                    try { writer.WriteLine(line); }
                    catch { /* 磁盘满/被占用：继续排空，绝不回压生产者 */ }
                }
                else if (session.Queue.IsCompleted)
                {
                    break;
                }
                if (Environment.TickCount64 - lastFlush >= FlushIntervalMs)
                {
                    try { writer.Flush(); } catch { }
                    lastFlush = Environment.TickCount64;
                }
            }
            if (session.Dropped > 0)
            {
                try { writer.WriteLine($"# dropped {session.Dropped} lines"); }
                catch { }
            }
        }
        catch { }
        finally
        {
            try { writer?.Dispose(); } catch { }
            session.Queue.Dispose();
        }
    }

    /// <summary>只保留最近 KeepFiles 个 engine-*.log，按文件名排序（= 时间顺序）删最旧的。</summary>
    private static void TrimOld(string dir)
    {
        try
        {
            var files = Directory.GetFiles(dir, "engine-*.log")
                                 .OrderBy(f => f, StringComparer.Ordinal)
                                 .ToList();
            for (var i = 0; i < files.Count - KeepFiles; i++)
                try { File.Delete(files[i]); } catch { }
        }
        catch { }
    }

    public void Dispose()
    {
        Session? session;
        lock (_gate)
        {
            session = _session;
            _session = null;
        }
        session?.Stop(wait: true);
    }

    internal static void RunSelfTest()
    {
        var root = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "llm-logfile-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = string.Empty;
        try
        {
            var log = new LogFile();
            try
            {
                log.Begin(root, "selftest");
                path = log.Path;
                Check(!string.IsNullOrEmpty(path), "path created");
                for (var i = 0; i < 1000; i++) log.Write("line-" + i);
            }
            finally
            {
                log.Dispose();
            }

            var lines = File.ReadAllLines(path);
            Check(lines.Length == 1001, "queued lines flushed");
            Check(lines[0].StartsWith("# ", StringComparison.Ordinal), "header written");
            Check(lines[^1] == "line-999", "queue preserves order");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("LogFile selftest failed: " + name);
    }

    private sealed class Session
    {
        private readonly BlockingCollection<string> _queue = new(QueueCapacity);
        private readonly Thread _worker;
        private long _dropped;

        internal Session(string directory, string path, string engineDisplay)
        {
            Directory = directory;
            Path = path;
            EngineDisplay = engineDisplay;
            _worker = new Thread(() => WriteLoop(this))
            {
                IsBackground = true,
                Name = "engine-log-file",
            };
        }

        internal string Directory { get; }
        internal string Path { get; }
        internal string EngineDisplay { get; }
        internal BlockingCollection<string> Queue => _queue;
        internal long Dropped => Interlocked.Read(ref _dropped);

        internal void Start() => _worker.Start();

        internal bool TryWrite(string line)
        {
            try
            {
                if (_queue.TryAdd(line)) return true;
            }
            catch (InvalidOperationException) { }
            Interlocked.Increment(ref _dropped);
            return false;
        }

        internal void Stop(bool wait)
        {
            try { _queue.CompleteAdding(); } catch (ObjectDisposedException) { }
            if (!wait) return;
            try { _worker.Join(3000); } catch (ThreadStateException) { }
        }
    }
}
