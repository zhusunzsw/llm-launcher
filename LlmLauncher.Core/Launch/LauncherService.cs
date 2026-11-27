using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using LlmLauncher.Data;

namespace LlmLauncher.Core;

/// <summary>启动引擎、转发日志、停止进程树。</summary>
public sealed class LauncherService : IDisposable
{
    private readonly object _gate = new();
    private Process? _proc;
    private ActiveRun? _run;
    // 进程级种子 + CAS 分配：同一进程内的多个 LauncherService 实例也不会重复。
    // Unix 毫秒占高 44 位左右，PID 低 20 位放低位；当前时间远未触及 long 上限。
    private static readonly long RunIdSeed = CreateRunIdSeed();
    private static long _runIdSequence = RunIdSeed;
    // 「这次退出是我方 Stop() 杀的」标记。按 Process 实例比对，不用布尔量：布尔量在新旧进程
    // 交接时会串味（旧进程的 Exited 晚到，会把新进程的崩溃误判成主动停止）。
    private Process? _stopRequestedFor;

    public EngineOutputHub Output { get; } = new();

    /// <summary>当前或最近一次运行快照。</summary>
    public ActiveRun? CurrentRun
    {
        get { lock (_gate) return _run; }
    }

    public long CurrentRunId
    {
        get { lock (_gate) return _run?.RunId ?? 0; }
    }

    /// <summary>引擎进程的启动时刻；未运行时为 null。UI 用它算存活时间。</summary>
    public DateTime? StartedAt
    {
        get { lock (_gate) return _proc != null ? _run?.StartedAt : null; }
    }

    /// <summary>已存活时长；未运行时为 null。</summary>
    public TimeSpan? Uptime
    {
        get
        {
            lock (_gate)
            {
                if (_proc == null || _run?.StartedAt is not { } t) return null;
                return DateTime.Now - t;
            }
        }
    }

    /// <summary>子进程退出时触发。**在后台线程**。参数 = RunId + 退出代码；<paramref name="code"/> 之外还带
    /// <c>userRequested</c>：true 表示这次退出是我方 <see cref="Stop"/> 杀的，false 表示引擎自己退出/崩溃。
    /// 引擎被 taskkill 时退出代码同样是 1，只看代码会把每次「停止」都误判成失败（见 docs/modules/launch.md）。</summary>
    public event Action<long, int, bool>? Exited;

    /// <summary>启动、停止和退出引起状态变化时触发；事件可能在后台线程。</summary>
    public event Action<ActiveRun>? RunChanged;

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

    public bool IsCurrentRun(long runId)
    {
        lock (_gate) return _proc != null && _run?.RunId == runId;
    }

    private bool IsLatestRun(long runId)
    {
        lock (_gate) return _run?.RunId == runId;
    }

    public long Start(LaunchPlan plan, out string error)
    {
        error = string.Empty;

        if (!File.Exists(plan.BinaryPath)) { error = $"找不到可执行文件: {plan.BinaryPath}"; return 0; }
        if (!File.Exists(plan.ModelPath))  { error = $"模型文件不存在: {plan.ModelPath}"; return 0; }

        var psi = new ProcessStartInfo
        {
            FileName               = plan.BinaryPath,
            UseShellExecute        = false,   // 必须 false，否则拿不到 stdout/stderr
            CreateNoWindow         = true,
            WorkingDirectory       = plan.WorkingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError  = true,
            // 两个引擎都输出 UTF-8；不设则 WinExe 无控制台时按系统 ANSI(936) 解码 → 中文乱码
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding  = System.Text.Encoding.UTF8,
        };
        foreach (var a in plan.Arguments) psi.ArgumentList.Add(a);

        foreach (var kv in plan.Environment)
            psi.Environment[kv.Key] = kv.Value;

        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        Process? stale;
        long runId;
        ActiveRun starting;
        lock (_gate)
        {
            if (_proc != null)
            {
                var alive = false;
                try { alive = !_proc.HasExited; } catch { }
                if (alive)
                {
                    p.Dispose();
                    error = "已有引擎在运行，请先停止。";
                    return 0;
                }
            }

            stale = _proc;
            runId = AllocateRunId();
            _proc = p;
            _stopRequestedFor = null;
            starting = _run = new ActiveRun(runId, RunState.Starting, plan, null, null, false, null);
        }

        stale?.Dispose();
        p.OutputDataReceived += (_, e) => OnOutput(runId, e);
        p.ErrorDataReceived  += (_, e) => OnError(runId, e);
        p.Exited             += (_, e) => OnExited(runId, p, e);
        Output.BeginRun(starting);
        RaiseRunChanged(starting);

        var started = false;
        try
        {
            foreach (var kv in plan.Environment)
                Append(runId, $"[env] {kv.Key}={LaunchPlanBuilder.LogEnvValue(kv.Key, kv.Value)}");
            Append(runId, $"[cmd] {plan.LogCommand}");
            if (!p.Start())
            {
                FailStart(runId, p, "Process.Start 返回 false");
                error = "Process.Start 返回 false";
                return 0;
            }
            started = true;

            ActiveRun? changed = null;
            lock (_gate)
            {
                if (ReferenceEquals(_proc, p) && _run?.RunId == runId && _run.State == RunState.Starting)
                {
                    _run = _run with { State = RunState.Running, StartedAt = DateTime.Now };
                    changed = _run;
                }
            }
            if (changed != null) RaiseRunChanged(changed);

            try
            {
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
            }
            catch (Exception ex) when ((ex is InvalidOperationException || ex is ObjectDisposedException) && HasExited(p))
            {
                // 极快退出：Exited 事件负责最终状态，启动本身已成功接受。
            }
            return runId;
        }
        catch (Exception ex)
        {
            if (started)
            {
                ActiveRun? changed = null;
                lock (_gate)
                {
                    if (_run?.RunId == runId && ReferenceEquals(_proc, p))
                    {
                        _run = _run with
                        {
                            State = RunState.Running,
                            StartedAt = _run.StartedAt ?? DateTime.Now,
                            Error = "启动后日志读取失败：" + ex.Message,
                        };
                        changed = _run;
                    }
                }
                if (changed != null) RaiseRunChanged(changed);
                error = "启动后日志读取失败：" + ex.Message;
                return runId;
            }

            FailStart(runId, p, $"启动异常: {ex.Message}");
            error = $"启动异常: {ex.Message}";
            return 0;
        }
    }

    /// <summary>停止当前进程并等待结果。失败时保留进程引用，允许重试。</summary>
    public async System.Threading.Tasks.Task<StopResult> StopAsync()
    {
        Process? p;
        long runId;
        ActiveRun? changed = null;
        lock (_gate)
        {
            p = _proc;
            runId = _run?.RunId ?? 0;
            if (p == null)
                return new StopResult(true, false, null, null);

            _stopRequestedFor = p;
            if (_run != null)
            {
                _run = _run with { State = RunState.Stopping, Error = null };
                changed = _run;
            }
        }
        if (changed != null) RaiseRunChanged(changed);

        var errors = await System.Threading.Tasks.Task.Run(() => KillTree(p)).ConfigureAwait(false);
        if (HasExited(p))
        {
            var code = ExitCode(p);
            FinalizeExit(runId, p, code);
            return new StopResult(true, false, code, null);
        }

        var why = errors.Count > 0 ? string.Join("；", errors) : "进程仍在运行";
        lock (_gate)
        {
            if (ReferenceEquals(_proc, p) && _run?.RunId == runId)
            {
                _run = _run with { State = RunState.Running, Error = why };
                changed = _run;
            }
            else changed = null;
        }
        if (changed != null) RaiseRunChanged(changed);
        return new StopResult(false, true, null, "停止失败：" + why);
    }

    public StopResult Stop() => StopAsync().GetAwaiter().GetResult();

    public void Dispose() => Stop();

    private List<string> KillTree(Process p)
    {
        var errors = new List<string>();
        try
        {
            if (!HasExited(p))
            {
                var psi = new ProcessStartInfo
                {
                    FileName              = Path.Combine(Environment.SystemDirectory, "taskkill.exe"),
                    UseShellExecute       = false,
                    CreateNoWindow        = true,
                    RedirectStandardOutput = true,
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
        catch (Exception ex) { errors.Add("taskkill：" + ex.Message); }

        try { if (!HasExited(p)) p.Kill(entireProcessTree: true); }
        catch (Exception ex) { errors.Add("Kill：" + ex.Message); }

        try { p.WaitForExit(3000); }
        catch (Exception ex) { errors.Add("等待退出：" + ex.Message); }
        return errors;
    }

    private void OnOutput(long runId, DataReceivedEventArgs e)
    {
        if (IsLatestRun(runId)) Append(runId, e.Data);
    }

    private void OnError(long runId, DataReceivedEventArgs e)
    {
        // DataReceivedEventArgs.Data 在**流结束时为 null**。不判空就会拼出非空的
        // "[stderr] "，Append 的空值短路失效 → 日志里每次收流都多一条伪 stderr 行。
        if (string.IsNullOrEmpty(e.Data)) return;
        if (IsLatestRun(runId)) Append(runId, "[stderr] " + e.Data);
    }

    private void OnExited(long runId, Process p, EventArgs e)
    {
        if (!FinalizeExit(runId, p, ExitCode(p)))
            p.Dispose();   // 旧会话迟到事件：不再影响当前状态，但进程对象仍要释放
    }

    private bool FinalizeExit(long runId, Process p, int code)
    {
        bool userRequested;
        ActiveRun? changed;
        lock (_gate)
        {
            if (_run?.RunId != runId || !ReferenceEquals(_proc, p))
                return false;

            userRequested = ReferenceEquals(_stopRequestedFor, p);
            _stopRequestedFor = null;
            _proc = null;
            _run = _run with
            {
                State = userRequested || code == 0 ? RunState.Stopped : RunState.Failed,
                ExitCode = code,
                UserRequestedStop = userRequested,
                Error = userRequested || code == 0 ? null : $"退出代码 {code}",
            };
            changed = _run;
        }
        p.Dispose();

        Append(runId, $"[done] 进程已退出，退出代码: {code}" + (userRequested ? "（用户请求停止）" : ""));
        if (changed != null) RaiseRunChanged(changed);
        RaiseExited(runId, code, userRequested);
        return true;
    }

    private void FailStart(long runId, Process p, string message)
    {
        ActiveRun? changed = null;
        lock (_gate)
        {
            if (ReferenceEquals(_proc, p) && _run?.RunId == runId)
            {
                _proc = null;
                _stopRequestedFor = null;
                _run = _run with { State = RunState.Failed, Error = message };
                changed = _run;
            }
        }
        p.Dispose();
        if (changed != null) RaiseRunChanged(changed);
    }

    private static bool HasExited(Process p)
    {
        try { return p.HasExited; } catch { return true; }
    }

    private static int ExitCode(Process p)
    {
        try { return p.ExitCode; } catch { return -1; }
    }

    private void Append(long runId, string? line)
    {
        if (string.IsNullOrEmpty(line)) return;
        Output.Append(runId, line);
    }

    private void RaiseRunChanged(ActiveRun run)
    {
        var handlers = RunChanged;
        if (handlers == null) return;
        foreach (Action<ActiveRun> handler in handlers.GetInvocationList())
        {
            try { handler(run); }
            catch { }
        }
    }

    private void RaiseExited(long runId, int code, bool userRequested)
    {
        var handlers = Exited;
        if (handlers == null) return;
        foreach (Action<long, int, bool> handler in handlers.GetInvocationList())
        {
            try { handler(runId, code, userRequested); }
            catch { }
        }
    }

    private const int RunIdProcessBits = 20;
    private const long RunIdProcessMask = (1L << RunIdProcessBits) - 1L;

    private static long CreateRunIdSeed()
    {
        var unixMilliseconds = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var processBits = (uint)Environment.ProcessId & (uint)RunIdProcessMask;
        if (unixMilliseconds <= 0 || unixMilliseconds > (long.MaxValue >> RunIdProcessBits))
        {
            // 正常时钟不会走到这里；兜底仍保持正数且不与 PID 低位重叠。
            var ticks = DateTimeOffset.UtcNow.Ticks & long.MaxValue & ~RunIdProcessMask;
            return ticks | processBits;
        }
        return ((unixMilliseconds << RunIdProcessBits) | processBits) & long.MaxValue;
    }

    private static long AllocateRunId()
    {
        while (true)
        {
            var current = Volatile.Read(ref _runIdSequence);
            if (current == long.MaxValue)
                throw new InvalidOperationException("RunId 序号空间已耗尽");
            var next = current + 1;
            if (Interlocked.CompareExchange(ref _runIdSequence, next, current) == current)
                return next;
        }
    }

    internal static long RunIdSeedForSelfTest() => RunIdSeed;

    internal static long AllocateRunIdForSelfTest() => AllocateRunId();

    internal static void RunSelfTest()
    {
        Check((RunIdSeedForSelfTest() & RunIdProcessMask) ==
              ((uint)Environment.ProcessId & (uint)RunIdProcessMask),
              "run id seed carries process id");
        var allocated = new HashSet<long>();
        System.Threading.Tasks.Parallel.For(0, 256, _ =>
        {
            var id = AllocateRunIdForSelfTest();
            lock (allocated) allocated.Add(id);
        });
        Check(allocated.Count == 256 && allocated.All(id => id > 0),
              "run id allocation is process-wide, unique and positive");

        var system = Environment.SystemDirectory;
        var ping = Path.Combine(system, "ping.exe");
        var cmd = Path.Combine(system, "cmd.exe");
        if (!File.Exists(ping) || !File.Exists(cmd))
            throw new InvalidOperationException("LauncherService selftest failed: system commands missing");

        var engine = new LlmLauncher.Data.Engine
        {
            Name = "selftest",
            Display = "selftest",
            ModelFormat = "exe",
            BinaryPath = cmd,
            BinaryName = "cmd",
            DefaultArgs = new[] { "127.0.0.1", "-n", "5" },
            Capabilities = EngineCapabilities.Create(
                "exe", "/c", string.Empty, false, "none", false, "/", null, null),
        };
        var model = new LlmLauncher.Data.Model
        {
            Display = "ping selftest",
            Path = ping,
        };
        var plan = LaunchPlanBuilder.Build(engine, model, null, null);

        using var svc = new LauncherService();
        var first = svc.Start(plan, out var firstError);
        if (first <= 0) throw new InvalidOperationException("LauncherService selftest start failed: " + firstError);
        Check(svc.IsRunning && svc.CurrentRun?.RunId == first, "run id assigned before process start");

        var firstStop = svc.StopAsync().GetAwaiter().GetResult();
        Check(firstStop.Success && !svc.IsRunning, "stop waits for process exit");
        Check(svc.CurrentRun is { State: RunState.Stopped, RunId: var stoppedId } && stoppedId == first,
              "exit keeps same run id");

        var second = svc.Start(plan, out var secondError);
        if (second <= 0) throw new InvalidOperationException("LauncherService selftest restart failed: " + secondError);
        Check(second > first, "run id monotonic");
        Check(!svc.IsCurrentRun(first) && svc.CurrentRunId == second, "old run no longer current");
        var secondStop = svc.StopAsync().GetAwaiter().GetResult();
        Check(secondStop.Success && !svc.IsRunning, "restart stop succeeds");
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("LauncherService selftest failed: " + name);
    }
}
