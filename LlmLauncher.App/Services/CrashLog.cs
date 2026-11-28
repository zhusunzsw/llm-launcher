using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using LlmLauncher.Core;

namespace LlmLauncher.Services;

/// <summary>
/// 未处理异常落盘：闪退时在 logs\software\crash\yyyy\MM\ 留一份完整堆栈。
/// 崩溃现场只有 WER（用户看不到、我们也拿不到），所以这里兜住三处：
/// UI 线程（Arc/Avalonia 的异常默认只弹一个框就结束进程）、后台线程、未观察的 Task。
/// 写入失败一律吞掉 —— 崩溃路径上再抛异常没有意义。
/// </summary>
internal static class CrashLog
{
    private const int DefaultKeepFiles = 5;
    private static readonly object Sync = new();
    private static string? _appRoot;
    private static string? _appRootBase;
    private static bool _enabled;
    private static int _keepFiles = DefaultKeepFiles;
    private static int _sequence;
    private static int _installed;

    /// <summary>兼容旧调用；默认配置关闭落盘，运行时可通过 <see cref="Configure"/> 开启。</summary>
    public static void Install(string appRoot)
    {
        try
        {
            Install(appRoot, new CrashLoggingConfig(), null);
        }
        catch
        {
            // 安装发生在启动早期，日志基础设施本身不能拖垮启动。
        }
    }

    /// <summary>安装异常订阅；是否落盘以及保留份数由配置决定。</summary>
    public static void Install(string appRoot, CrashLoggingConfig config, string? folder = null)
    {
        if (Interlocked.Exchange(ref _installed, 1) == 1) return;

        try
        {
            lock (Sync)
            {
                _appRootBase = appRoot;
                _appRoot = LogStorage.ResolveLogsRoot(appRoot, folder);
                ApplyConfig(config);
            }

            AppDomain.CurrentDomain.UnhandledException += (_, e) => Write("AppDomain", e.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                try
                {
                    // 退出时被掐断的连接会留下未观察的 SocketException（995 操作中止）——
                    // 它不杀进程（.NET 默认只是忽略），记下来只会让每次正常退出都多一份「崩溃日志」。
                    if (!IsShutdownNoise(e.Exception)) Write("TaskScheduler", e.Exception);
                }
                catch
                {
                    // 噪声判断或异常摘要失败也不能让终结器再次抛异常。
                }
                finally
                {
                    try { e.SetObserved(); }
                    catch { }
                }
            };
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                Write("Dispatcher", e.Exception);
                // 不设 Handled：界面状态已经不可信，交给进程退出，但日志先落地。
            };
        }
        catch
        {
            // 即使 Avalonia 调度器不可用，AppDomain / Task 的已安装订阅仍然有效。
        }
    }

    /// <summary>运行时切换落盘开关与保留份数；关闭后后续事件不再写文件。</summary>
    public static void Configure(CrashLoggingConfig config, string? folder = null)
    {
        try
        {
            lock (Sync)
            {
                _appRoot = LogStorage.ResolveLogsRoot(_appRootBase ?? string.Empty, folder);
                ApplyConfig(config);
            }
        }
        catch
        {
            // 设置页保存失败不应反过来制造一次崩溃。
        }
    }

    /// <summary>连接在退出时被中止 / 对象已释放：都是关闭阶段的正常副作用，不算崩溃。</summary>
    private static bool IsShutdownNoise(Exception? ex)
    {
        return ex switch
        {
            null => true,
            AggregateException aggregate => aggregate.InnerExceptions.Count > 0 &&
                                           aggregate.InnerExceptions.All(IsShutdownNoise),
            System.Net.Sockets.SocketException socket => socket.SocketErrorCode is
                System.Net.Sockets.SocketError.OperationAborted or System.Net.Sockets.SocketError.Shutdown,
            ObjectDisposedException or OperationCanceledException => true,
            _ => false
        };
    }

    /// <summary>IR-11：噪声分类表 + 开关、目录、保留份数与重名保护的自检。</summary>
    internal static void RunSelfTest()
    {
        Check(IsShutdownNoise(null), "crash log null noise");
        Check(IsShutdownNoise(new SocketException((int)SocketError.OperationAborted)), "crash log socket aborted");
        Check(IsShutdownNoise(new SocketException((int)SocketError.Shutdown)), "crash log socket shutdown");
        Check(!IsShutdownNoise(new SocketException((int)SocketError.ConnectionRefused)), "crash log socket refused is real");
        Check(IsShutdownNoise(new AggregateException(new ObjectDisposedException("x"))), "crash log aggregate noise");
        Check(!IsShutdownNoise(new AggregateException(new InvalidOperationException("x"))), "crash log aggregate real");
        Check(IsShutdownNoise(new OperationCanceledException()), "crash log canceled");
        Check(!IsShutdownNoise(new InvalidOperationException("x")), "crash log real exception");

        var root = Path.Combine(Path.GetTempPath(), "llm-launcher-crash-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            var disabled = new CrashLoggingConfig { Enabled = false, KeepFiles = 2 };
            Configure(disabled);
            WriteForSelfTest(root, "SelfTest", "disabled", FixedStamp);
            Note("SelfTest", "disabled-note");
            Check(!Directory.Exists(Path.Combine(root, "logs")), "crash log disabled creates no directory");

            var enabled = new CrashLoggingConfig { Enabled = true, KeepFiles = 2 };
            Configure(enabled);
            WriteForSelfTest(root, "SelfTest", "first", FixedStamp);
            var newRoot = Path.Combine(root, "logs", "software", "crash");
            var expected = Path.Combine(
                newRoot,
                FixedStamp.ToString("yyyy", CultureInfo.InvariantCulture),
                FixedStamp.ToString("MM", CultureInfo.InvariantCulture),
                CrashFileName(FixedStamp, 1));
            Check(File.Exists(expected), "crash log enabled writes expected dated path");
            Check(Directory.GetFiles(root, "crash-*.log", SearchOption.AllDirectories).Length == 1,
                "crash log enabled writes exactly one file");

            // 同一毫秒再写一份：序号必须递增，不能覆盖前一份。
            WriteForSelfTest(root, "SelfTest", "second", FixedStamp);
            Check(Directory.GetFiles(root, "crash-*.log", SearchOption.AllDirectories).Length == 2,
                "crash log same timestamp does not overwrite");
            Check(File.ReadAllText(expected).Contains("first", StringComparison.Ordinal),
                "crash log first same-timestamp file remains intact");

            // 让新目录里的两份变旧，再放入三份更新的旧根目录日志。
            // 随后触发一次清理，应全局只留「最新写入 + 旧根目录最新一份」。
            foreach (var path in Directory.GetFiles(newRoot, "crash-*.log", SearchOption.AllDirectories))
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-10));

            var legacyRoot = Path.Combine(root, "logs");
            for (var i = 1; i <= 3; i++)
            {
                var path = Path.Combine(legacyRoot, $"crash-legacy-{i}.log");
                File.WriteAllText(path, $"legacy-{i}", Encoding.UTF8);
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-i));
            }

            WriteForSelfTest(root, "SelfTest", "third", FixedStamp.AddSeconds(1));
            Check(Directory.GetFiles(root, "crash-*.log", SearchOption.AllDirectories).Length == 2,
                "crash log prune counts new and legacy directories globally");
            Check(Directory.GetFiles(newRoot, "crash-*.log", SearchOption.AllDirectories).Length == 1,
                "crash log prune keeps newest new-layout file");
            Check(File.Exists(Path.Combine(legacyRoot, "crash-legacy-1.log")),
                "crash log prune keeps newest legacy file in place");
            Check(Directory.GetFiles(legacyRoot, "crash-*.log", SearchOption.TopDirectoryOnly).Length == 1,
                "crash log prune removes excess legacy root files");

            Configure(disabled);
            WriteForSelfTest(root, "SelfTest", "disabled-again", FixedStamp.AddSeconds(2));
            Check(Directory.GetFiles(root, "crash-*.log", SearchOption.AllDirectories).Length == 2,
                "crash log runtime disable stops later writes");

            Configure(enabled);
            WriteForSelfTest(root, "SelfTest", "enabled-again", FixedStamp.AddSeconds(3));
            Check(Directory.GetFiles(root, "crash-*.log", SearchOption.AllDirectories).Length == 2,
                "crash log runtime enable resumes writes and retention");

            // 预先占用下一个完整文件名，验证 CreateNew 冲突分支也不会覆盖已有文件。
            Configure(new CrashLoggingConfig { Enabled = true, KeepFiles = 5 });
            var collisionStamp = FixedStamp.AddSeconds(4);
            var collisionDir = Path.Combine(
                newRoot,
                collisionStamp.ToString("yyyy", CultureInfo.InvariantCulture),
                collisionStamp.ToString("MM", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(collisionDir);
            var collisionPath = Path.Combine(collisionDir, CrashFileName(collisionStamp, 5));
            File.WriteAllText(collisionPath, "sentinel", Encoding.UTF8);
            WriteForSelfTest(root, "SelfTest", "after-collision", collisionStamp);
            Check(File.ReadAllText(collisionPath).Contains("sentinel", StringComparison.Ordinal),
                "crash log existing full filename is not overwritten");
            Check(File.Exists(Path.Combine(collisionDir, CrashFileName(collisionStamp, 6))),
                "crash log filename collision advances sequence");
        }
        finally
        {
            Reset();
            try
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
            catch
            {
                // 自检临时目录清理失败不影响断言结果。
            }
        }
    }

    private static readonly DateTime FixedStamp = new(2026, 11, 27, 12, 34, 56, 789, DateTimeKind.Local);

    private static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException("selftest: " + name);
    }

    private static void Write(string source, Exception? ex)
    {
        try
        {
            var body = new StringBuilder();
            body.AppendLine(ex?.ToString() ?? "(没有异常对象)");
            WriteRaw(source, body);
        }
        catch
        {
            // 自定义异常的 ToString 也可能失败；崩溃路径必须保持安静。
        }
    }

    /// <summary>非异常但需要事后对账的事件（如退出超时），同样落到崩溃日志目录。</summary>
    public static void Note(string source, string message)
    {
        try
        {
            var body = new StringBuilder();
            body.AppendLine(message);
            WriteRaw(source, body);
        }
        catch
        {
            // Note 常由退出链调用，不能把正常退出变成二次异常。
        }
    }

    private static void WriteRaw(string source, StringBuilder body)
    {
        try
        {
            lock (Sync)
            {
                WriteRawCore(source, body, DateTime.Now);
            }
        }
        catch
        {
            // 目录、磁盘、权限或并发删除失败均 best-effort。
        }
    }

    /// <summary>仅供自检：直接走真实写入/清理链，但不安装或触发任何 AppDomain 事件。</summary>
    internal static void WriteForSelfTest(string appRoot, string source, string message, DateTime stamp)
    {
        try
        {
            lock (Sync)
            {
                _appRootBase = appRoot;
                _appRoot = LogStorage.ResolveLogsRoot(appRoot, null);
                var body = new StringBuilder();
                body.AppendLine(message);
                WriteRawCore(source, body, stamp);
            }
        }
        catch
        {
            // 自检辅助入口也保持与生产写入相同的不抛异常契约。
        }
    }

    /// <summary>仅供自检恢复静态状态；不触碰已安装的进程级事件订阅。</summary>
    internal static void Reset()
    {
        lock (Sync)
        {
            _appRoot = null;
            _appRootBase = null;
            _enabled = false;
            _keepFiles = DefaultKeepFiles;
            _sequence = 0;
        }
    }

    private static void ApplyConfig(CrashLoggingConfig? config)
    {
        _enabled = config?.Enabled ?? false;
        _keepFiles = config?.KeepFiles ?? DefaultKeepFiles;
        if (_enabled) PruneCore();
    }

    private static string CrashFileName(DateTime stamp, int sequence)
        => $"crash-{stamp.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)}-pid{Environment.ProcessId}-{sequence}.log";

    private static void WriteRawCore(string source, StringBuilder body, DateTime stamp)
    {
        if (!_enabled || _appRoot is not string appRoot) return;

        var dir = Path.Combine(
            appRoot,
            "software",
            "crash",
            stamp.ToString("yyyy", CultureInfo.InvariantCulture),
            stamp.ToString("MM", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(dir);

        var sb = new StringBuilder();
        sb.AppendLine($"时间    {stamp:yyyy-MM-dd HH:mm:ss.fff}");
        sb.AppendLine($"来源    {source}");
        sb.AppendLine($"进程    {Environment.ProcessPath}");
        sb.AppendLine($"运行库  {Environment.Version} / {Environment.OSVersion}");
        sb.AppendLine();
        sb.Append(body.ToString());

        while (true)
        {
            var sequence = ++_sequence;
            var path = Path.Combine(dir, CrashFileName(stamp, sequence));
            FileStream stream;
            try
            {
                // CreateNew 保证即使时间戳、PID、序号都相同，也绝不覆盖已有现场。
                stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            }
            catch (IOException) when (File.Exists(path))
            {
                continue;
            }

            using (stream)
            using (var writer = new StreamWriter(stream, Encoding.UTF8))
            {
                // 保留原有 Encoding.UTF8 的 BOM 行为，避免改变既有日志读取端假设。
                writer.Write(sb.ToString());
            }

            PruneCore();
            return;
        }
    }

    /// <summary>全局按 LastWriteTimeUtc 只留最近几份；旧根目录文件留在原处，不迁移。</summary>
    private static void PruneCore()
    {
        try
        {
            if (_appRoot is not string appRoot) return;

            var legacyRoot = Path.Combine(_appRootBase ?? appRoot, "logs");
            var newRoot = Path.Combine(appRoot, "software", "crash");
            var files = new List<FileInfo>();

            try
            {
                if (Directory.Exists(newRoot))
                    files.AddRange(new DirectoryInfo(newRoot).EnumerateFiles("crash-*.log", SearchOption.AllDirectories));
            }
            catch
            {
                // 新目录不可读时仍尝试清理旧根目录。
            }

            try
            {
                if (Directory.Exists(legacyRoot))
                    files.AddRange(new DirectoryInfo(legacyRoot).GetFiles("crash-*.log", SearchOption.TopDirectoryOnly));
            }
            catch
            {
                // 旧根目录不可读时保留已枚举到的新目录列表。
            }

            files.Sort((a, b) =>
            {
                var byTime = b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc);
                return byTime != 0 ? byTime : StringComparer.Ordinal.Compare(a.FullName, b.FullName);
            });

            var keep = Math.Max(0, _keepFiles);
            for (var i = keep; i < files.Count; i++)
            {
                try { files[i].Delete(); }
                catch { }
            }
        }
        catch
        {
            // 清理失败不能影响主流程，更不能覆盖原始异常。
        }
    }
}
