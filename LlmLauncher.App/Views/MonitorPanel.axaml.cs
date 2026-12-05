using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using TKCode.Arc;

namespace LlmLauncher.Views;

/// <summary>EM-01 监控面板（主窗页面与独立监控壳共用同一 VM）。只负责按内容宽度排硬件卡片。</summary>
public partial class MonitorPanel : UserControl
{
    private const double HardwareMinCellWidth = 220;
    private const double HardwareCellHeight = 162;
    private const double HardwareSpacing = 8;
    private const int HardwareCards = 5;   // CPU / GPU / 内存 / 显存 / 风扇
    private const double ContentHorizontalMargin = 24;

    /// <summary>独立壳专用动作（置顶 / 清峰值 / 复位）；主窗内嵌时保持关闭。</summary>
    public static readonly StyledProperty<bool> ShowWindowActionsProperty =
        AvaloniaProperty.Register<MonitorPanel, bool>(nameof(ShowWindowActions));

    public bool ShowWindowActions
    {
        get => GetValue(ShowWindowActionsProperty);
        set => SetValue(ShowWindowActionsProperty, value);
    }

    /// <summary>最近请求表只在主窗监控页显示；独立壳（页矮，一屏看硬件）关掉。</summary>
    public static readonly StyledProperty<bool> ShowRequestTableProperty =
        AvaloniaProperty.Register<MonitorPanel, bool>(nameof(ShowRequestTable), defaultValue: true);

    public bool ShowRequestTable
    {
        get => GetValue(ShowRequestTableProperty);
        set => SetValue(ShowRequestTableProperty, value);
    }

    public MonitorPanel()
    {
        InitializeComponent();
        SizeChanged += OnSizeChanged;
        Loaded += OnLoaded;
    }

    protected override void OnPropertyChanged(Avalonia.AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ShowWindowActionsProperty)
            WindowActions.IsVisible = change.GetNewValue<bool>();
        else if (change.Property == ShowRequestTableProperty)
            RequestTableBand.IsVisible = change.GetNewValue<bool>();
    }

    private void OnLoaded(object? sender, RoutedEventArgs e) => ApplyLayout(Bounds.Width);

    private void OnSizeChanged(object? sender, SizeChangedEventArgs e) => ApplyLayout(e.NewSize.Width);

    /// <summary>TilePanel 的格子默认按正方形测量；显式给行数与卡片高度，避免硬件区留下大块空高。</summary>
    private void ApplyLayout(double width)
    {
        // 与页面/独立壳的实际内容宽度一致（StackPanel 左右各 12 DIP）；不再压到 1000，否则宽窗里整块内容居中缩成一条。
        var contentWidth = width - ContentHorizontalMargin;
        if (contentWidth <= 0) return;

        HardwareTilePanel.Width = contentWidth;
        // 列数由「每列至少 HardwareMinCellWidth + 列间留白」推导，阈值不再写死：1→2→3→4→5 逐档试。
        var columns = 1;
        while (columns < HardwareCards && contentWidth >= HardwareMinCellWidth * (columns + 1) + HardwareSpacing * columns)
            columns++;
        var rows = (int)Math.Ceiling(HardwareCards / (double)columns);
        HardwareTilePanel.Columns = columns;
        HardwareTilePanel.Rows = rows;
        HardwareTilePanel.Height = rows * HardwareCellHeight + (rows - 1) * HardwareSpacing;

        // 紧凑带：8 个事实等分一行；不足一格最小宽就折成两行，绝不把某一格挤成半格再留一片空白。
        const int stripCells = 9;   // CPU 温/CPU 功/GPU 温/显存温/GPU 功/频率/PCIe/SSD 温/磁盘
        const double stripSpacing = 6;
        const double stripMinCell = 150;
        const double stripHeight = 60;
        var stripColumns = stripCells;
        while (stripColumns > 2 && contentWidth < stripMinCell * stripColumns + stripSpacing * (stripColumns - 1))
            stripColumns--;
        var stripRows = (int)Math.Ceiling(stripCells / (double)stripColumns);
        CompactTilePanel.Width = contentWidth;
        CompactTilePanel.Columns = stripColumns;
        CompactTilePanel.Rows = stripRows;
        CompactTilePanel.Height = stripRows * stripHeight + (stripRows - 1) * stripSpacing;
    }
}
