using System;
using Avalonia;
using Avalonia.Controls;
using LlmLauncher.Core;
using LlmLauncher.Services;
using LlmLauncher.ViewModels;
using TKCode.Arc;

namespace LlmLauncher;

public partial class MainWindow : ArcWindow
{
    private bool _exitRequested;   // 仅托盘「退出」置 true；点 X 只隐藏到托盘
    private readonly MainViewModel _vm;
    private readonly UiState _ui;
    private UiState.Rect? _lastNormalRect;

    internal event Action? ExitRequested;

    public MainWindow(MainViewModel vm, UiState ui)
    {
        InitializeComponent();
        _vm = vm;
        _ui = ui;
        DataContext = vm;
        MainViewHost.Initialize(vm);

        if (WindowGeometry.Restore(this, ui.MainWindow)) _lastNormalRect = WindowGeometry.Capture(this);
        PropertyChanged += OnWindowPropertyChanged;
        Closing += OnClosing;
    }

    // 设计器 / XAML 预览用；运行时由 App 注入共享的 VM 与 UiState。
    public MainWindow() : this(new MainViewModel(
        new ConfigService(),
        new CatalogService(),
        new ParamService(),
        new ParamImportService(new ConfigService()),
        new LauncherService(),
        UiState.Load(new ConfigService().StateRoot),
        new LogFile(),
        new SoftwareLog(),
        new DialogService(),
        new NotificationService()), UiState.Load(new ConfigService().StateRoot))
    {
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty)
        {
            _vm.SetWindowVisible(IsVisible && WindowState != WindowState.Minimized);
            return;
        }
        if (e.Property == WindowStateProperty && WindowState == WindowState.Normal)
        {
            _lastNormalRect = WindowGeometry.Capture(this);
            _vm.SetWindowVisible(IsVisible);
        }
        else if (e.Property == WindowStateProperty && WindowState == WindowState.Minimized)
        {
            _vm.SetWindowVisible(false);
        }
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_exitRequested) { SaveGeometry(); return; }  // 真退出，放行
        e.Cancel = true;

        var choice = await _vm.Dialogs.ShowCloseAsync(_vm.IsRunning, _vm.BenchRunning);
        if (choice == CloseChoice.Minimize) { SaveGeometry(); Hide(); return; }
        if (choice != CloseChoice.Exit) return;          // Esc / 遮罩 / 取消

        if (_vm.IsRunning &&
            !await _vm.Dialogs.ConfirmAsync("确认退出", "引擎仍在运行，退出将强制停止它。继续？",
                "退出", "取消"))
            return;

        if (_vm.BenchRunning && !await _vm.ConfirmBenchCloseAsync()) return;

        SaveGeometry();
        _exitRequested = true;
        ExitRequested?.Invoke();
    }

    private void SaveGeometry()
    {
        var rect = WindowState == WindowState.Normal ? WindowGeometry.Capture(this) : _lastNormalRect;
        if (rect is null) return;
        // AV-08：只写「主窗」键，且必须用 App 注入的共享 UiState —— 监控窗的「监控窗」键由它自己的 View 写。
        _ui.MainWindow = rect;
        _ui.Save(_vm.StateRoot);
    }

    /// <summary>从托盘 / 单实例唤醒拿回主窗；可重复调用。</summary>
    internal void ShowFromTray()
    {
        if (_exitRequested) return;
        if (!IsVisible) Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>托盘「退出」：打关闭守门，让 Closing 放行。</summary>
    internal void OnExit()
    {
        _exitRequested = true;
        Close();
    }

    /// <summary>隐藏时的通知回显文本（验收读真实控件文本）。</summary>
    internal TextBlock NotificationEcho => MainViewHost.FindControl<TextBlock>("NotificationEcho")!;
}
