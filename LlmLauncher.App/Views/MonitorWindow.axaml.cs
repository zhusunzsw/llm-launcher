using System;
using Avalonia;
using Avalonia.Controls;
using LlmLauncher.Core;
using LlmLauncher.Services;
using LlmLauncher.ViewModels;
using TKCode.Arc;

namespace LlmLauncher.Views;

/// <summary>EM-01 监控独立窗：只是主窗监控页的另一个宿主，VM 与采样计数共享；
/// 关闭只 Detach，不 Dispose（主窗页面可能还开着）。几何走 UiState 的「监控窗」键。</summary>
public partial class MonitorWindow : ArcWindow
{
    private readonly MonitorViewModel _vm;
    private readonly UiState _ui;
    private bool _saved;

    public MonitorWindow()
    {
        InitializeComponent();
        _vm = null!;
        _ui = null!;
    }

    internal MonitorWindow(MonitorViewModel vm, UiState ui) : this()
    {
        _vm = vm;
        _ui = ui;
        DataContext = vm;
        WindowGeometry.Restore(this, ui.MonitorWindow);
        Closing += OnClosing;
        Closed += OnClosed;
        vm.ResetBoundsRequested += OnResetBounds;
        vm.AttachView();
    }

    internal MonitorViewModel ViewModel => _vm;

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_saved) return;
        _saved = true;
        try
        {
            _vm.SaveGeometry(WindowGeometry.Capture(this));
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _vm.ResetBoundsRequested -= OnResetBounds;
        Closing -= OnClosing;
        Closed -= OnClosed;
        _vm.DetachView();
    }

    /// <summary>重置为默认 940×660 并居中到拥有者窗口（或当前屏幕工作区）。</summary>
    private void OnResetBounds()
    {
        const double w = 940, h = 660;
        Width = w;
        Height = h;
        try
        {
            var scale = RenderScaling;
            var working = Owner is not null
                ? Screens.ScreenFromWindow(Owner)?.WorkingArea
                : Screens.ScreenFromWindow(this)?.WorkingArea;
            if (working is { } wa)
                Position = new PixelPoint(
                    (int)(wa.X + (wa.Width - w * scale) / 2),
                    (int)(wa.Y + (wa.Height - h * scale) / 2));
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }
}
