using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace LlmLauncher.Core;

/// <summary>把引擎输出落盘。UI 的 RichTextBox 封顶 2000 行且「清空」一键即清，
/// 而 L3 全面测跑半小时以上 —— 启动期那几行（KV 池容量、绑定端口、加载失败原因）恰恰最有用，
/// 却最先被裁掉。这里给它们一份不被 UI 影响、也不怕误点清空的副本。
///
/// 一次引擎启动 = 一个文件（<c>logs/engine-yyyyMMdd-HHmmss.log</c>）；只保留最近 <c>KeepFiles</c> 个。
/// 写入在**后台线程**（LauncherService.LogLine 的触发线程），所以内部加锁；任何 IO 异常都吞掉——
/// 日志副本失败绝不能让引擎启动或界面受影响。</summary>
public sealed class LogFile : IDisposable
{
    private const int KeepFiles = 10;

    private readonly object _gate = new();
    private StreamWriter? _w;
    private string _path = string.Empty;

    /// <summary>本次落盘的文件路径（没成功打开时为空）。</summary>
    public string Path => _path;

    /// <summary>在 <paramref name="appRoot"/> 下的 logs/ 里开一个新文件并清掉超量的旧文件。</summary>
    public void Begin(string appRoot, string engineDisplay)
    {
        try
        {
            var dir = System.IO.Path.Combine(appRoot, "logs");
            Directory.CreateDirectory(dir);
            // 带毫秒：秒级时间戳下「停止后立刻重启」会撞进同一文件名（append: false 直接把上一次的日志截掉）。
            // 毫秒撞名的概率对人工点击可忽略。
            _path = System.IO.Path.Combine(dir, $"engine-{DateTime.Now:yyyyMMdd-HHmmss-fff}.log");

            lock (_gate)
            {
                _w?.Dispose();
                _w = new StreamWriter(_path, append: false, new UTF8Encoding(false)) { AutoFlush = true };
                _w.WriteLine($"# {DateTime.Now:yyyy-MM-dd HH:mm:ss} · {engineDisplay}");
            }
            TrimOld(dir);
        }
        catch { _w = null; _path = string.Empty; }
    }

    public void Write(string line)
    {
        lock (_gate)
        {
            if (_w == null) return;
            try { _w.WriteLine(line); } catch { /* 磁盘满/被占用：放弃副本，不影响主流程 */ }
        }
    }

    /// <summary>只保留最近 <see cref="KeepFiles"/> 个 engine-*.log，按文件名排序（= 时间顺序）删最旧的。</summary>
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
        lock (_gate) { _w?.Dispose(); _w = null; }
    }
}
