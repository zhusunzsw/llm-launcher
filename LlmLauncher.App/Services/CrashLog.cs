using System;
using System.IO;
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
            Write("TaskScheduler", e.Exception);
            e.SetObserved();
        };
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Write("Dispatcher", e.Exception);
            // 不设 Handled：界面状态已经不可信，交给进程退出，但日志先落地。
        };
    }

    private static void Write(string source, Exception? ex)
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
            sb.AppendLine(ex?.ToString() ?? "(没有异常对象)");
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
