using System;
using Avalonia;
using Avalonia.Controls;
using LlmLauncher.Core;
using LlmLauncher.Services;
using LlmLauncher.ViewModels;

namespace LlmLauncher.Views;

/// <summary>AV-08 独立性能监控窗。几何走 AV-06 的 WindowGeometry（位置物理像素、尺寸 DIP，屏外回退），
/// 写共享 UiState 的「监控窗」键，不与主窗的「主窗」键互相覆盖。</summary>
public partial class MonitorView : Window
{
    private readonly MonitorViewModel _vm;
    private readonly UiState _ui;
    private bool _saved;

    public MonitorView()
    {
        InitializeComponent();
        _vm = null!;
        _ui = null!;
    }

    internal MonitorView(MonitorViewModel vm, UiState ui) : this()
    {
        _vm = vm;
        _ui = ui;
        DataContext = vm;
        WindowGeometry.Restore(this, ui.MonitorWindow);
        Closing += OnClosing;
        Closed += OnClosed;
        vm.CloseRequested += OnCloseRequested;
        vm.ResetBoundsRequested += OnResetBounds;
    }

    internal MonitorViewModel ViewModel => _vm;

    private void OnCloseRequested()
    {
        _vm.MarkClosing();
        Close();
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_saved) return;
        _saved = true;
        _vm.MarkClosing();
        try
        {
            _vm.SaveGeometry(WindowGeometry.Capture(this));
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _vm.CloseRequested -= OnCloseRequested;
        _vm.ResetBoundsRequested -= OnResetBounds;
        Closing -= OnClosing;
        Closed -= OnClosed;
        _vm.Dispose();
    }

    /// <summary>重置为 900×760 并居中到拥有者窗口（或当前屏幕工作区）。</summary>
    private void OnResetBounds()
    {
        const double w = 900, h = 760;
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
