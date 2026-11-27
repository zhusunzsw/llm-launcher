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

    /// <summary>几何还原成功时不再用主窗位置覆盖用户上次保存的位置。</summary>
    internal bool GeometryRestored { get; }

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
        GeometryRestored = WindowGeometry.Restore(this, ui.MonitorWindow);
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

    /// <summary>居中到指定窗口所在屏幕；独立壳不设 Owner，因此这里只算位置，不建立从属关系。</summary>
    internal void CenterOn(WindowBase? relativeTo)
    {
        try
        {
            var screen = relativeTo is null
                ? Screens.ScreenFromWindow(this)
                : Screens.ScreenFromWindow(relativeTo);
            var working = screen?.WorkingArea;
            if (working is not { } wa) return;

            var scale = screen?.Scaling ?? 0;
            if (scale <= 0) scale = RenderScaling > 0 ? RenderScaling : 1;
            Position = new PixelPoint(
                (int)(wa.X + (wa.Width - Width * scale) / 2),
                (int)(wa.Y + (wa.Height - Height * scale) / 2));
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    /// <summary>重置为默认 940×660 并居中到当前窗口所在屏幕。</summary>
    private void OnResetBounds()
    {
        const double w = 940, h = 660;
        Width = w;
        Height = h;
        CenterOn(Owner);
    }
}
