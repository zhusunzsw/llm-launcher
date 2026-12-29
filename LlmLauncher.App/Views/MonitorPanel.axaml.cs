using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace LlmLauncher.Views;

/// <summary>EM-01 监控面板（主窗页面与独立监控壳共用同一 VM）。#77 起只切桌面 / 窄窗两档布局。</summary>
public partial class MonitorPanel : UserControl
{
    /// <summary>面板宽度小于此值进入窄窗：GPU 主卡在上、主机卡在下；不按像素逐列推算。
    /// 1140 保证桌面 GPU 卡三列每列留出约 159 DIP 内容宽，功耗均值/峰值行不截断。</summary>
    private const double NarrowBreakpoint = 1140;

    private bool? _narrow;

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

    /// <summary>#77：SizeChanged 只切桌面 / 窄窗两档；列宽、行高与卡片尺寸来自 XAML 与两档常量。</summary>
    private void ApplyLayout(double width)
    {
        if (width <= 0) return;
        var narrow = width < NarrowBreakpoint;
        if (_narrow == narrow) return;
        _narrow = narrow;
        PanelRoot.Classes.Set("narrow", narrow);

        GpuCard.Padding = new Thickness(14, 12);
        if (narrow)
        {
            HardwareGrid.ColumnDefinitions = new ColumnDefinitions("*");
            HardwareGrid.RowDefinitions = new RowDefinitions("Auto,Auto");
            Grid.SetColumn(GpuCard, 0);
            Grid.SetRow(GpuCard, 0);
            Grid.SetColumn(HostCard, 0);
            Grid.SetRow(HostCard, 1);
            HardwareGrid.ColumnSpacing = 0;
            HardwareGrid.RowSpacing = 2;
            GpuCard.Height = 188;
            HostCard.Height = 184;
            HostCard.Padding = new Thickness(12, 10);
            HostGrid.RowSpacing = 5;
            GpuMainGrid.ColumnDefinitions[0].Width = new GridLength(92);
        }
        else
        {
            HardwareGrid.ColumnDefinitions = new ColumnDefinitions("*,392");
            HardwareGrid.RowDefinitions = new RowDefinitions("Auto");
            Grid.SetColumn(GpuCard, 0);
            Grid.SetRow(GpuCard, 0);
            Grid.SetColumn(HostCard, 1);
            Grid.SetRow(HostCard, 0);
            HardwareGrid.ColumnSpacing = 12;
            HardwareGrid.RowSpacing = 0;
            GpuCard.Height = 228;
            HostCard.Height = 228;
            HostCard.Padding = new Thickness(14, 12);
            HostGrid.RowSpacing = 6;
            GpuMainGrid.ColumnDefinitions[0].Width = new GridLength(108);
        }
    }
}
