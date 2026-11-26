using System;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;

namespace LlmLauncher.Services;

/// <summary>
/// 未处理异常落盘：闪退时 logs\crash-*.log 留一份完整堆栈。
/// 崩溃现场只有 WER（用户看不到、我们也拿不到），所以这里兜住三处：
/// UI 线程（Arc/Avalonia 的异常默认只弹一个框就结束进程）、后台线程、未观察的 Task。
/// 写入失败一律吞掉 —— 崩溃路径上再抛异常没有意义。
/// </summary>
internal static class CrashLog
{
    private const int KeepFiles = 5;
    private static string? _dir;
    private static int _installed;

    public static void Install(string appRoot)
    {
        if (Interlocked.Exchange(ref _installed, 1) == 1) return;
        _dir = Path.Combine(appRoot, "logs");

        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write("AppDomain", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            // 退出时被掐断的连接会留下未观察的 SocketException（995 操作中止）——
            // 它不杀进程（.NET 默认只是忽略），记下来只会让每次正常退出都多一份「崩溃日志」。
            if (!IsShutdownNoise(e.Exception)) Write("TaskScheduler", e.Exception);
            e.SetObserved();
        };
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Write("Dispatcher", e.Exception);
            // 不设 Handled：界面状态已经不可信，交给进程退出，但日志先落地。
        };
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

    /// <summary>IR-11：噪声分类表 —— 关闭阶段的连接中止/释放不算崩溃，真异常才算。</summary>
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
    }

    private static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException("selftest: " + name);
    }

    private static void Write(string source, Exception? ex)
    {
        var body = new StringBuilder();
        body.AppendLine(ex?.ToString() ?? "(没有异常对象)");
        WriteRaw(source, body);
    }

    /// <summary>非异常但需要事后对账的事件（如退出超时），同样落到 logs\。</summary>
    public static void Note(string source, string message)
    {
        var body = new StringBuilder();
        body.AppendLine(message);
        WriteRaw(source, body);
    }

    private static void WriteRaw(string source, StringBuilder body)
    {
        try
        {
            if (_dir is null) return;
            Directory.CreateDirectory(_dir);
            var stamp = DateTime.Now;
            var path = Path.Combine(_dir, $"crash-{stamp:yyyyMMdd-HHmmss-fff}.log");
            var sb = new StringBuilder();
            sb.AppendLine($"时间    {stamp:yyyy-MM-dd HH:mm:ss.fff}");
            sb.AppendLine($"来源    {source}");
            sb.AppendLine($"进程    {Environment.ProcessPath}");
            sb.AppendLine($"运行库  {Environment.Version} / {Environment.OSVersion}");
            sb.AppendLine();
            sb.Append(body.ToString());
            File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
            Prune();
        }
        catch { }
    }

    /// <summary>只留最近几份，免得反复崩溃把日志目录塞满。</summary>
    private static void Prune()
    {
        try
        {
            var files = new DirectoryInfo(_dir!).GetFiles("crash-*.log");
            Array.Sort(files, (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
            for (var i = KeepFiles; i < files.Length; i++) files[i].Delete();
        }
        catch { }
    }
}
