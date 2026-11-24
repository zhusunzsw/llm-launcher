using System;
using Avalonia;
using Avalonia.Controls;
using LlmLauncher.Core;
using LlmLauncher.Services;
using LlmLauncher.ViewModels;
using TKCode.Arc;

namespace LlmLauncher.Views;

/// <summary>AV-08 独立性能监控窗。几何走 AV-06 的 WindowGeometry（位置物理像素、尺寸 DIP，屏外回退），
/// 写共享 UiState 的「监控窗」键，不与主窗的「主窗」键互相覆盖。</summary>
public partial class MonitorView : ArcWindow
{
    private const double HardwareMinCellWidth = 220;
    private const double HardwareCellHeight = 104;
    private const double HardwareSpacing = 8;
    private const double ContentHorizontalMargin = 24;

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
        SizeChanged += OnSizeChanged;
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
        SizeChanged -= OnSizeChanged;
        Closing -= OnClosing;
        Closed -= OnClosed;
        _vm.Dispose();
    }

    /// <summary>TilePanel 的格子默认按正方形测量；显式按当前窗口宽度给出行数和卡片高度，避免硬件区留下大块空高。</summary>
    private void OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var contentWidth = Math.Min(1000, e.NewSize.Width - ContentHorizontalMargin);
        if (contentWidth <= 0) return;

        HardwareTilePanel.Width = contentWidth;
        var columns = contentWidth >= HardwareMinCellWidth * 4 + HardwareSpacing * 3 ? 4
                    : contentWidth >= HardwareMinCellWidth * 2 + HardwareSpacing ? 2
                    : 1;
        var rows = (int)Math.Ceiling(4.0 / columns);
        HardwareTilePanel.Columns = columns;
        HardwareTilePanel.Rows = rows;
        TilePanel.SetColumnSpan(VramTile, columns == 4 ? 1 : columns);
        HardwareTilePanel.Height = rows * HardwareCellHeight + (rows - 1) * HardwareSpacing;
    }

    /// <summary>重置为监控窗默认 940×660 并居中到拥有者窗口（或当前屏幕工作区）。</summary>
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
