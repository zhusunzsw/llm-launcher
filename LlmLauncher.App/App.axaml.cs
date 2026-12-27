using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using TKCode.Arc;
using TKCode.Arc.Motion;
using LlmLauncher.Services;
using LlmLauncher.ViewModels;

namespace LlmLauncher;

public partial class App : Application
{
    private IClassicDesktopStyleApplicationLifetime? _desk;
    private Thread? _watcher;
    private volatile bool _closing;
    private MainViewModel? _vm;
    private INotificationService? _notifications;
    private Core.SoftwareLog? _softwareLog;
    // AV-08：主窗与监控窗共用同一份 UiState（「主窗」/「监控窗」两个键互不覆盖）。
    private Core.UiState? _ui;
    private string? _appRoot;
    private bool _exitInProgress;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // ArcTheme.Manager 在 UseArc 配置完成前访问会抛异常；BuildAvaloniaApp 已注册 Arc，
        // 到这里才安全。Arc 不读系统偏好，动效级别只能自己从 ui-state.json 恢复。
        var cfg = new Core.ConfigService();
        var logging = cfg.GetLoggingSettings();
        // 先装崩溃落盘：之后任何未处理异常都会在日志根目录下留堆栈（需启用）。
        CrashLog.Install(cfg.StateRoot, logging.Crash, logging.Folder);
        var softwareLog = new Core.SoftwareLog();
        softwareLog.Configure(cfg.StateRoot, logging.Software, logging.Folder);
        _softwareLog = softwareLog;
        Audit("app.starting",
            $"version={typeof(App).Assembly.GetName().Version?.ToString() ?? "—"}; pid={Environment.ProcessId}; " +
            $"os={Environment.OSVersion.VersionString}; runtime={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; appRoot={cfg.AppRoot}; stateRoot={cfg.StateRoot}");
        var ui = Core.UiState.Load(cfg.StateRoot);
        _ui = ui;                 // AV-08：监控窗几何最终落盘也用这一份
        _appRoot = cfg.StateRoot;
        var level = Enum.TryParse<ArcMotionLevel>(ui.MotionLevel, out var parsed) ? parsed : ArcMotionLevel.Full;
        ArcTheme.Apply(t => t.MotionLevel(level));

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desk)
        {
            _desk = desk;
            desk.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desk.ShutdownRequested += (_, _) => _closing = true;

            // AV-04/05 + AV-06：构造 Core 服务并注入 VM；UiState 只有这一份，App 与窗口共享。
            var dialogs = new DialogService();
            var notifications = new NotificationService();
            var tray = new TrayIconService();
            _notifications = notifications;
            var vm = new MainViewModel(
                cfg,
                new Core.CatalogService(),
                new Core.ParamService(),
                new Core.ParamImportService(cfg),
                new Core.LauncherService(),
                ui,
                new Core.LogFile(),
                softwareLog,
                dialogs,
                notifications);
            _vm = vm;
            vm.Announced += a => notifications.Show(a.Title, a.Message, a.Type);
            vm.TrayStateChanged += (state, model) => tray.SetTrayState(state, model);
            vm.TrayCommandStateChanged += (canStart, canStop) => tray.SetCommandState(canStart, canStop);

            var mainWindow = new MainWindow(vm, ui);
            mainWindow.ExitRequested += () => OnExit(null!, EventArgs.Empty);
            desk.MainWindow = mainWindow;
            notifications.Attach(mainWindow, mainWindow.NotificationEcho);
            tray.Attach(
                this,
                ShowFromTrayCore,
                () => OnOpenMonitor(this, EventArgs.Empty),
                () => OnToggleModel(this, EventArgs.Empty));
            tray.SetCommandState(vm.CanStart, vm.CanStop);
            Audit("app.started", "desktop initialized; tray and main window ready");

            // watcher 必须在 OnFrameworkInitializationCompleted 之后启动 ——
            // 否则 Dispatcher 尚未起来，Post 会抛 PlatformNotSupportedException。
            var activate = Program.ActivateEvent;
            if (activate is not null)
            {
                _watcher = new Thread(() => WatchActivate(activate))
                {
                    IsBackground = true,
                    Name = "单实例唤醒",
                };
                _watcher.Start();
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void Audit(string eventName, string message, string level = "Info")
    {
        try { _softwareLog?.Write(level, eventName, message); } catch { }
    }

    /// <summary>后台等单实例唤醒事件；句柄被 Main 的 using 释放时以 ObjectDisposedException 退出。</summary>
    private void WatchActivate(EventWaitHandle activate)
    {
        while (true)
        {
            try { activate.WaitOne(); }
            catch (ObjectDisposedException) { return; }   // Main 已返回，进程正在退出

            if (_closing) return;

            // Post 本身也要防 Dispatcher 已停；回调里的 guard 防窗口已关/正在关。
            try { Dispatcher.UIThread.Post(ShowFromTrayCore); }
            catch (ObjectDisposedException) { return; }
            catch (InvalidOperationException) { }         // Dispatcher 刚停，等下一次
        }
    }

    private void OnShowMain(object? sender, EventArgs e) => ShowFromTrayCore();

    private void OnOpenMonitor(object? sender, EventArgs e)
    {
        if (_closing || _vm is null) return;
        _vm.OpenMonitorWindowCommand.Execute(null);
    }

    private void OnToggleModel(object? sender, EventArgs e)
    {
        if (_closing || _vm is null) return;
        if (_vm.CanStop) _vm.StopCommand.Execute(null);
        else if (_vm.CanStart) _vm.StartCommand.Execute(null);
    }

    private void ShowFromTrayCore()
    {
        if (_closing) return;
        if (_desk?.MainWindow is not MainWindow mw) return;
        try { mw.ShowFromTray(); }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
        _notifications?.Flush();   // 隐藏期间排队的通知此时才弹（回显仍留在状态栏）
    }

    // IR-01：退出流程不能是 async void —— 异常会从 ExitAsync 逃出去，跳过 finally 里的 Shutdown，
    // 留下还在跑的引擎进程。事件只负责启动流程，所有异常在 ExitAsync 内部吞掉。
    private void OnExit(object? sender, EventArgs e) => _ = ExitAsync();

    // 停止引擎本身已有 taskkill/Kill/WaitForExit 各段超时，但失败后会同步重试一轮；
    // 退出再等 10 秒还没收尾就放弃等待，先关进程，别让窗口卡成「未响应」。
    private static readonly TimeSpan ShutdownGrace = TimeSpan.FromSeconds(10);

    private async Task ExitAsync()
    {
        if (_exitInProgress) return;
        _exitInProgress = true;
        _closing = true;
        var shutdownDeadline = DateTime.UtcNow + ShutdownGrace;
        var timedOut = false;
        Audit("app.exit_requested", $"pid={Environment.ProcessId}");

        try
        {
            try { _vm?.MarkClosing(); } catch { }
            if (_desk?.MainWindow is MainWindow mw)
            {
                try { mw.OnExit(); } catch { }
            }
            if (_vm is not null)
            {
                // 最后 1 秒留给软件日志/状态收尾；VM 拿到的是绝对 deadline 的真实剩余预算。
                var remaining = shutdownDeadline - DateTime.UtcNow;
                var softwareReserve = remaining > TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : remaining;
                var vmBudget = remaining - softwareReserve;
                if (vmBudget <= TimeSpan.Zero)
                {
                    timedOut = true;
                    Audit("app.exit_timeout", "退出预算已耗尽，跳过 VM 等待", "Error");
                }
                else
                {
                    var dispose = _vm.DisposeAsync(vmBudget).AsTask();
                    var done = await Task.WhenAny(dispose, Task.Delay(vmBudget));
                    if (done != dispose)
                    {
                        timedOut = true;
                        _ = dispose.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                        Audit("app.exit_timeout", $"VM 停止与日志收尾在 {vmBudget.TotalSeconds:0.0} 秒内未完成", "Error");
                    }
                    else
                    {
                        try { await dispose; } catch { }
                    }
                }
            }
        }
        catch { }
        finally
        {
            // 先排入最后一条软件事件；随后优先尝试崩溃备注，再给 UI 状态保存一个小上限，
            // 剩余时间全部留给软件日志排空，避免 ui-state.json 慢盘吃掉日志预留。
            Audit("app.exited", "application shutdown complete");
            var remaining = shutdownDeadline - DateTime.UtcNow;
            if (timedOut && remaining >= TimeSpan.FromMilliseconds(250))
            {
                var crash = Task.Run(() => CrashLog.Note("退出超时",
                    "停止引擎或日志排空超时，先结束进程（引擎可能残留，详见 logs/ 里的 shutdown 记录）。"));
                var crashDelay = Task.Delay(TimeSpan.FromMilliseconds(250));
                if (await Task.WhenAny(crash, crashDelay) == crash)
                {
                    try { await crash; } catch { }
                }
                else
                {
                    _ = crash.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                }
            }

            remaining = shutdownDeadline - DateTime.UtcNow;
            var softwareReserve = remaining > TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : remaining;
            var uiBudget = remaining - softwareReserve;
            if (uiBudget > TimeSpan.FromMilliseconds(250)) uiBudget = TimeSpan.FromMilliseconds(250);
            if (uiBudget > TimeSpan.Zero)
            {
                // UiState 保存是同步磁盘工作；放到线程池并限制在 250ms 内，绝不等待到 deadline。
                var save = Task.Run(() =>
                {
                    try { _ui?.Save(_appRoot!); }
                    catch (ObjectDisposedException) { }
                    catch (InvalidOperationException) { }
                });
                var saveDelay = Task.Delay(uiBudget);
                if (await Task.WhenAny(save, saveDelay) == save)
                {
                    try { await save; } catch { }
                }
                else
                {
                    _ = save.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                }
            }
            remaining = shutdownDeadline - DateTime.UtcNow;
            try { _softwareLog?.Dispose(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero); } catch { }
            try { _desk?.Shutdown(); } catch { }
        }
    }
}
