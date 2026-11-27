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
        // 先装崩溃落盘：之后任何未处理异常都会在 AppRoot\logs\crash-*.log 留堆栈。
        CrashLog.Install(cfg.AppRoot);
        var ui = Core.UiState.Load(cfg.AppRoot);
        _ui = ui;                 // AV-08：监控窗几何最终落盘也用这一份
        _appRoot = cfg.AppRoot;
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
                new Core.LauncherService(),
                ui,
                new Core.LogFile(),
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

        try
        {
            try { _vm?.MarkClosing(); } catch { }
            if (_desk?.MainWindow is MainWindow mw)
            {
                try { mw.OnExit(); } catch { }
            }
            if (_vm is not null)
            {
                var dispose = _vm.DisposeAsync().AsTask();
                var done = await Task.WhenAny(dispose, Task.Delay(ShutdownGrace));
                if (done != dispose)
                {
                    _ = dispose.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                    CrashLog.Note("退出超时", $"停止引擎在 {ShutdownGrace.TotalSeconds:0} 秒内未完成，先结束进程（引擎可能残留，详见 logs/ 里的 shutdown 记录）。");
                }
                else
                {
                    try { await dispose; } catch { }
                }
            }
        }
        catch { }
        finally
        {
            // 保存几何和退出进程都不能被停止引擎失败挡住。
            try { _ui?.Save(_appRoot!); } catch (ObjectDisposedException) { } catch (InvalidOperationException) { }
            try { _desk?.Shutdown(); } catch { }
        }
    }
}
