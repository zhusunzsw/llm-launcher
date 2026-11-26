using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using TKCode.Arc;

namespace LlmLauncher.Views;

/// <summary>EM-01 监控面板（主窗页面与独立监控壳共用同一 VM）。只负责按内容宽度排硬件卡片。</summary>
public partial class MonitorPanel : UserControl
{
    private const double HardwareMinCellWidth = 220;
    private const double HardwareCellHeight = 104;
    private const double HardwareSpacing = 8;
    private const double ContentHorizontalMargin = 24;

    public MonitorPanel()
    {
        InitializeComponent();
        SizeChanged += OnSizeChanged;
        Loaded += OnLoaded;
    }

    private void OnLoaded(object? sender, RoutedEventArgs e) => ApplyLayout(Bounds.Width);

    private void OnSizeChanged(object? sender, SizeChangedEventArgs e) => ApplyLayout(e.NewSize.Width);

    /// <summary>TilePanel 的格子默认按正方形测量；显式给行数与卡片高度，避免硬件区留下大块空高。</summary>
    private void ApplyLayout(double width)
    {
        var contentWidth = Math.Min(1000, width - ContentHorizontalMargin);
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
}
