using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using LlmLauncher.Data;

namespace LlmLauncher.Core;

/// <summary>启动引擎、转发日志、停止进程树。</summary>
public sealed class LauncherService : IDisposable
{
    private readonly object _gate = new();
    private Process? _proc;
    private DateTime? _startedAt;
    // 「这次退出是我方 Stop() 杀的」标记。按 Process 实例比对，不用布尔量：布尔量在新旧进程
    // 交接时会串味（旧进程的 Exited 晚到，会把新进程的崩溃误判成主动停止）。
    private Process? _stopRequestedFor;

    /// <summary>引擎进程的启动时刻；未运行时为 null。UI 用它算存活时间。</summary>
    public DateTime? StartedAt
    {
        get { lock (_gate) return _startedAt; }
    }

    /// <summary>已存活时长；未运行时为 null。</summary>
    public TimeSpan? Uptime
    {
        get { lock (_gate) return _startedAt is { } t ? DateTime.Now - t : null; }
    }

    /// <summary>子进程每产出一行日志触发。**在后台线程**，UI 必须 Invoke 回主线程（见 docs/modules/launch.md）</summary>
    public event Action<string>? LogLine;

    /// <summary>子进程退出时触发。**在后台线程**。参数 = 退出代码；<paramref name="code"/> 之外还带
    /// <c>userRequested</c>：true 表示这次退出是我方 <see cref="Stop"/> 杀的，false 表示引擎自己退出/崩溃。
    /// 引擎被 taskkill 时退出代码同样是 1，只看代码会把每次「停止」都误判成失败（见 docs/modules/launch.md）。</summary>
    public event Action<int, bool>? Exited;

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                var p = _proc;
                if (p == null) return false;
                try { return !p.HasExited; }
                catch { return false; }   // 已 Dispose 的 Process：不抛，视为已停（启动竞态兜底）
            }
        }
    }

    /// <summary>拼参数。确认对话框与真正启动**共用这一份**，保证"看到的 = 执行的"。
    /// <paramref name="portOverride"/> 非 null 时替换最后一个 <c>--port</c> 的值（没有该 flag 就追加），
    /// 用于「端口被占用 → 换一个空闲端口启动」。**替换而非追加**：追加会留下两个 --port，
    /// 最终哪个生效取决于引擎的解析实现，不是可依赖的契约。</summary>
    public static List<string> BuildArgs(Engine engine, Model model, Param? param, int? portOverride = null)
    {
        var args = new List<string>();

        // 传模型：llama 用 "-m <path>"；NInfer 的 ModelArgFlag 为空 ⇒ 位置参数 "<path>"
        if (!string.IsNullOrWhiteSpace(engine.ModelArgFlag))
            args.Add(engine.ModelArgFlag);
        args.Add(model.Path);

        // 二选一：有同名 .txt **且解析出参数**才只用 .txt；没有（或空/全注释）才用引擎默认参数。
        // 只看 HasFile 会让 0 字节/全注释的 .txt 把 --host/--port/--ngl 整体吞掉。
        if (param is { HasFile: true, Args.Count: > 0 })
            args.AddRange(param.Args);
        else
            args.AddRange(engine.DefaultArgs);

        if (portOverride is { } np)
        {
            var at = -1;
            for (var i = 0; i + 1 < args.Count; i++)
                if (args[i] == "--port") at = i + 1;   // 取最后一次出现
            if (at >= 0) args[at] = np.ToString(CultureInfo.InvariantCulture);
            else { args.Add("--port"); args.Add(np.ToString(CultureInfo.InvariantCulture)); }
        }

        return args;
    }

    /// <summary>可读命令行（仅为 UI 展示；启动走 ArgumentList）。</summary>
    public static string Preview(Engine engine, Model model, Param? param, int? portOverride = null) =>
        engine.BinaryPath + " " + string.Join(" ", BuildArgs(engine, model, param, portOverride).Select(Quote));

    private static string Quote(string a) =>
        a.Length > 0 && !a.Any(char.IsWhiteSpace) && a.IndexOf('"') < 0
            ? a
            : "\"" + a.Replace("\"", "\\\"") + "\"";

    public bool Start(Engine engine, Model model, Param? param,
                      IReadOnlyDictionary<string, string>? env, out string error, int? portOverride = null)
    {
        error = string.Empty;

        lock (_gate)
        {
            if (_proc != null && !_proc.HasExited)
            {
                error = "已有引擎在运行，请先停止。";
                return false;
            }
        }

        if (!File.Exists(engine.BinaryPath)) { error = $"找不到可执行文件: {engine.BinaryPath}"; return false; }
        if (!File.Exists(model.Path))        { error = $"模型文件不存在: {model.Path}"; return false; }

        var psi = new ProcessStartInfo
        {
            FileName               = engine.BinaryPath,
            UseShellExecute        = false,   // 必须 false，否则拿不到 stdout/stderr
            CreateNoWindow         = true,
            WorkingDirectory       = Path.GetDirectoryName(engine.BinaryPath) ?? Environment.CurrentDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError  = true,
            // 两个引擎都输出 UTF-8；不设则 WinExe 无控制台时按系统 ANSI(936) 解码 → 中文乱码
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding  = System.Text.Encoding.UTF8,
        };
        foreach (var a in BuildArgs(engine, model, param, portOverride)) psi.ArgumentList.Add(a);

        // 模型环境变量：UseShellExecute=false 时子进程继承本进程环境，这里逐条
        // 覆盖/新增 —— 等效于终端里先「set 变量名=值」再启动引擎。
        if (env != null)
            foreach (var kv in env)
            {
                if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                psi.Environment[kv.Key] = kv.Value;
                Append($"[env] {kv.Key}={kv.Value}");
            }

        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += OnOutput;     // DataReceivedEventHandler
        p.ErrorDataReceived  += OnError;
        p.Exited             += OnExited;     // EventHandler

        try
        {
            Append($"[cmd] {Preview(engine, model, param, portOverride)}");
            if (!p.Start())
            {
                p.Dispose();
                error = "Process.Start 返回 false";
                return false;
            }
            // 先置位 _proc 再 Begin*：子进程即使极快退出，OnExited 也能
            // ReferenceEquals(_proc, p) 命中并置 _proc=null，避免把已 Dispose 的
            // Process 挂到 _proc 上（启动竞态）。
            lock (_gate) { _proc = p; _startedAt = DateTime.Now; }
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            return true;
        }
        catch (Exception ex)
        {
            // Begin* 可能因子进程已退出而抛：清掉 _proc、dispose p，不留孤儿。
            lock (_gate) { if (ReferenceEquals(_proc, p)) { _proc = null; _startedAt = null; } }
            p?.Dispose();
            error = $"启动异常: {ex.Message}";
            return false;
        }
    }

    /// <summary>停止：先 taskkill 杀**整个进程树**（子进程也要清），再兜底 Kill。</summary>
    public void Stop()
    {
        Process? p;
        lock (_gate) { p = _proc; }

        if (p != null)
        {
            // 先登记「这次退出是我杀的」，再动手杀：Exited 可能在 taskkill 返回前后任意时刻到达，
            // 晚登记就会漏标。用实例比对而非布尔量，避免迟到事件串到下一个进程上。
            lock (_gate) { _stopRequestedFor = p; }
            try
            {
                if (!p.HasExited)
                {
                    // UseShellExecute 必须 false：true 时不允许重定向，会抛 InvalidOperationException
                    var psi = new ProcessStartInfo
                    {
                        FileName              = Path.Combine(Environment.SystemDirectory, "taskkill.exe"),
                        UseShellExecute       = false,
                        CreateNoWindow        = true,
                        RedirectStandardError = true,
                    };
                    psi.ArgumentList.Add("/F");
                    psi.ArgumentList.Add("/T");
                    psi.ArgumentList.Add("/PID");
                    psi.ArgumentList.Add(p.Id.ToString());
                    using var tk = Process.Start(psi);
                    tk?.WaitForExit(5000);
                }
            }
            catch { /* taskkill 失败不致命，下面还有 Kill */ }

            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
        }

        lock (_gate)
        {
            var done = _proc;
            _proc = null;
            _startedAt = null;
            done?.Dispose();
        }
    }

    public void Dispose() => Stop();

    private void OnOutput(object? s, DataReceivedEventArgs e) => Append(e.Data);

    private void OnError(object? s, DataReceivedEventArgs e)
    {
        // DataReceivedEventArgs.Data 在**流结束时为 null**。不判空就会拼出非空的
        // "[stderr] "，Append 的空值短路失效 → 日志里每次收流都多一条伪 stderr 行。
        if (string.IsNullOrEmpty(e.Data)) return;
        Append("[stderr] " + e.Data);
    }

    private void OnExited(object? s, EventArgs e)
    {
        var code = -1;
        var p = s as Process;
        try { if (p != null) code = p.ExitCode; } catch { }

        bool userRequested;
        lock (_gate)
        {
            userRequested = ReferenceEquals(_stopRequestedFor, p);
            if (userRequested) _stopRequestedFor = null;
            if (ReferenceEquals(_proc, p)) { _proc = null; _startedAt = null; }
        }
        p?.Dispose();

        // 日志仍记真实退出码（排障要原始值），但把「是不是我方杀的」一并写进去 —— 单看
        // 「退出代码: 1」没法区分「按了停止」和「引擎崩了」。
        Append($"[done] 进程已退出，退出代码: {code}" + (userRequested ? "（用户请求停止）" : ""));
        Exited?.Invoke(code, userRequested);
    }

    private void Append(string? line)
    {
        if (string.IsNullOrEmpty(line)) return;
        LogLine?.Invoke(line);   // 注意：在后台线程触发；切回 UI 线程由 MainForm 负责
    }
}
