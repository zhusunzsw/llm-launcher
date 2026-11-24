using System;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using TKCode.Arc;
using TKCode.Arc.Motion;
using LlmLauncher.ViewModels;

namespace LlmLauncher;

public partial class App : Application
{
    private IClassicDesktopStyleApplicationLifetime? _desk;
    private Thread? _watcher;
    private volatile bool _closing;
    private MainViewModel? _vm;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // ArcTheme.Manager 在 UseArc 配置完成前访问会抛异常；BuildAvaloniaApp 已注册 Arc，
        // 到这里才安全。Arc 不读系统偏好，动效级别只能自己从 ui-state.json 恢复。
        var cfg = new Core.ConfigService();
        var ui = Core.UiState.Load(cfg.AppRoot);
        var level = Enum.TryParse<ArcMotionLevel>(ui.MotionLevel, out var parsed) ? parsed : ArcMotionLevel.Full;
        ArcTheme.Apply(t => t.MotionLevel(level));

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desk)
        {
            _desk = desk;
            desk.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desk.ShutdownRequested += (_, _) => _closing = true;

            // AV-04/05：构造 Core 服务并注入 VM（与旧 MainForm.cs:23-33 的依赖一一对应）。
            var vm = new MainViewModel(
                cfg,
                new Core.CatalogService(),
                new Core.ParamService(),
                new Core.LauncherService(),
                ui,
                new Core.LogFile());
            _vm = vm;
            desk.MainWindow = new MainWindow(vm);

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

    private void ShowFromTrayCore()
    {
        if (_closing) return;
        if (_desk?.MainWindow is not MainWindow mw) return;
        try { mw.ShowFromTray(); }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private void OnExit(object? sender, EventArgs e)
    {
        _closing = true;
        _vm?.MarkClosing();
        if (_desk?.MainWindow is MainWindow mw) mw.OnExit();
        _vm?.Dispose();
        _desk?.Shutdown();
    }
}
