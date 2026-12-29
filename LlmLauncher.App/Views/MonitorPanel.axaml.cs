using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using LlmLauncher.ViewModels;

namespace LlmLauncher.Views;

/// <summary>EM-01 监控面板（主窗页面与独立监控壳共用同一 VM）。#77 起只切桌面 / 窄窗两档布局。</summary>
public partial class MonitorPanel : UserControl
{
    /// <summary>面板宽度小于此值进入窄窗：GPU 主卡在上、主机卡在下；不按像素逐列推算。
    /// 1140 保证桌面 GPU 卡三列每列留出约 159 DIP 内容宽，功耗均值/峰值行不截断。</summary>
    private const double NarrowBreakpoint = 1140;

    private bool? _narrow;
    private MonitorViewModel? _vm;
    private bool _loaded;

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
        Unloaded += OnUnloaded;
    }

    protected override void OnPropertyChanged(Avalonia.AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ShowWindowActionsProperty)
        {
            WindowActions.IsVisible = change.GetNewValue<bool>();
            // 独立壳 TitleBar 已显示页面标题：壳内页头不重复标题，只保留「实时 · 1s 刷新」。
            PageTitle.IsVisible = !change.GetNewValue<bool>();
        }
        else if (change.Property == ShowRequestTableProperty)
            RequestCard.IsVisible = change.GetNewValue<bool>();
        else if (change.Property == DataContextProperty)
        {
            if (_loaded) AttachViewModel();
            else _vm = DataContext as MonitorViewModel;
            ApplyModelRowLayout();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MonitorViewModel.HasExpertCard)) ApplyModelRowLayout();
    }

    /// <summary>#78 评审：只在面板挂进可视树时订阅 VM；独立监控窗反复开关不得累积 PropertyChanged 引用。</summary>
    private void AttachViewModel()
    {
        DetachViewModel();
        _vm = DataContext as MonitorViewModel;
        if (_vm != null) _vm.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void DetachViewModel()
    {
        if (_vm != null) _vm.PropertyChanged -= OnViewModelPropertyChanged;
        _vm = null;
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        _loaded = true;
        AttachViewModel();
        ApplyLayout(Bounds.Width);
        ApplyModelRowLayout();
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        _loaded = false;
        DetachViewModel();
    }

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
        ApplyModelRowLayout();
    }

    /// <summary>#78：02 模型使用第一行。桌面引擎 1fr | 专家 312 | 上下文 160；窄窗纵向堆叠，
    /// 专家卡隐藏时该列/行让位，引擎卡自动变宽不塌缩。</summary>
    private void ApplyModelRowLayout()
    {
        if (_narrow is not { } narrow) return;
        var hasExpert = _vm?.HasExpertCard ?? false;
        if (narrow)
        {
            ModelUsageGrid.ColumnDefinitions = new ColumnDefinitions("*");
            ModelUsageGrid.RowDefinitions = new RowDefinitions(hasExpert ? "Auto,Auto,Auto" : "Auto,Auto");
            ModelUsageGrid.ColumnSpacing = 0;
            ModelUsageGrid.RowSpacing = 8;
            SetCell(EngineCard, 0, 0);
            SetCell(ExpertCard, 0, 1);
            SetCell(ContextCard, 0, hasExpert ? 2 : 1);
            EngineCard.Height = 184;
            ExpertCard.Height = 106;
            ContextCard.Height = 106;

            // 专家缓存横向条：环 68px 居左；右侧标题 + 三组键值横排（键在上、值在下）。
            ExpertLayout.RowSpacing = 0;
            ExpertHead.IsVisible = false;
            ExpertCard.Padding = new Thickness(16, 0);
            ExpertInlineTitle.IsVisible = true;
            ExpertBody.ColumnSpacing = 14;
            ExpertGauge.Width = 84;
            ExpertGauge.Spacing = 4;
            ExpertStats.Spacing = 4;
            ExpertStats.VerticalAlignment = VerticalAlignment.Center;
            ExpertRows.Orientation = Orientation.Horizontal;
            ExpertRows.Spacing = 18;
            SetExpertRow(ExpertRowSlots, ExpertKeySlots, ExpertValSlots, stacked: true);
            SetExpertRow(ExpertRowCache, ExpertKeyCache, ExpertValCache, stacked: true);
            SetExpertRow(ExpertRowSpill, ExpertKeySpill, ExpertValSpill, stacked: true);

            // 上下文横向条：环 82px 居左；右侧标签 + 值（左对齐、两行垂直居中）。
            ContextCard.Padding = new Thickness(16, 0);
            ContextLayout.RowDefinitions = new RowDefinitions("*,*");
            ContextLayout.ColumnDefinitions = new ColumnDefinitions("Auto,*");
            ContextLayout.ColumnSpacing = 14;
            ContextLayout.RowSpacing = 0;
            ContextLayout.VerticalAlignment = VerticalAlignment.Stretch;
            Grid.SetRow(ContextRing, 0);
            Grid.SetColumn(ContextRing, 0);
            Grid.SetRowSpan(ContextRing, 2);
            Grid.SetColumnSpan(ContextRing, 1);
            ContextRing.HorizontalAlignment = HorizontalAlignment.Left;
            ContextRing.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(ContextLabel, 0);
            Grid.SetColumn(ContextLabel, 1);
            Grid.SetColumnSpan(ContextLabel, 1);
            ContextLabel.HorizontalAlignment = HorizontalAlignment.Left;
            ContextLabel.VerticalAlignment = VerticalAlignment.Bottom;
            ContextLabel.TextAlignment = TextAlignment.Left;
            ContextLabel.Margin = new Thickness(0, 0, 0, 1);
            Grid.SetRow(ContextValue, 1);
            Grid.SetColumn(ContextValue, 1);
            ContextValue.HorizontalAlignment = HorizontalAlignment.Left;
            ContextValue.VerticalAlignment = VerticalAlignment.Top;
            ContextValue.TextAlignment = TextAlignment.Left;
            ContextValue.Margin = new Thickness(0, 1, 0, 0);
        }
        else
        {
            ModelUsageGrid.ColumnDefinitions = new ColumnDefinitions(hasExpert ? "*,312,160" : "*,160");
            ModelUsageGrid.RowDefinitions = new RowDefinitions("Auto");
            ModelUsageGrid.ColumnSpacing = 12;
            ModelUsageGrid.RowSpacing = 0;
            SetCell(EngineCard, 0, 0);
            SetCell(ExpertCard, hasExpert ? 1 : 0, 0);
            SetCell(ContextCard, hasExpert ? 2 : 1, 0);
            EngineCard.Height = 198;
            ExpertCard.Height = 198;
            ContextCard.Height = 198;

            // 专家缓存纵列卡：头在卡顶，76px 环居左，右侧三行键值（键左值右）。
            ExpertLayout.RowSpacing = 6;
            ExpertHead.IsVisible = true;
            ExpertCard.Padding = new Thickness(14, 12);
            ExpertInlineTitle.IsVisible = false;
            ExpertBody.ColumnSpacing = 14;
            ExpertGauge.Width = 84;
            ExpertGauge.Spacing = 5;
            ExpertStats.Spacing = 0;
            ExpertStats.VerticalAlignment = VerticalAlignment.Center;
            ExpertRows.Orientation = Orientation.Vertical;
            ExpertRows.Spacing = 9;
            SetExpertRow(ExpertRowSlots, ExpertKeySlots, ExpertValSlots, stacked: false);
            SetExpertRow(ExpertRowCache, ExpertKeyCache, ExpertValCache, stacked: false);
            SetExpertRow(ExpertRowSpill, ExpertKeySpill, ExpertValSpill, stacked: false);

            // 上下文纵列卡：标签 → 104px 环 → 已用/上限，全部居中。
            ContextCard.Padding = new Thickness(10, 12);
            ContextLayout.RowDefinitions = new RowDefinitions("Auto,Auto,Auto");
            ContextLayout.ColumnDefinitions = new ColumnDefinitions("*");
            ContextLayout.ColumnSpacing = 0;
            ContextLayout.RowSpacing = 8;
            ContextLayout.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(ContextLabel, 0);
            Grid.SetColumn(ContextLabel, 0);
            Grid.SetColumnSpan(ContextLabel, 1);
            ContextLabel.HorizontalAlignment = HorizontalAlignment.Center;
            ContextLabel.VerticalAlignment = VerticalAlignment.Center;
            ContextLabel.TextAlignment = TextAlignment.Center;
            ContextLabel.Margin = default;
            Grid.SetRow(ContextRing, 1);
            Grid.SetColumn(ContextRing, 0);
            Grid.SetRowSpan(ContextRing, 1);
            Grid.SetColumnSpan(ContextRing, 1);
            ContextRing.HorizontalAlignment = HorizontalAlignment.Center;
            ContextRing.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(ContextValue, 2);
            Grid.SetColumn(ContextValue, 0);
            ContextValue.HorizontalAlignment = HorizontalAlignment.Center;
            ContextValue.VerticalAlignment = VerticalAlignment.Center;
            ContextValue.TextAlignment = TextAlignment.Center;
            ContextValue.Margin = default;
        }
    }

    private static void SetCell(Control control, int column, int row)
    {
        Grid.SetColumn(control, column);
        Grid.SetRow(control, row);
    }

    private static void SetExpertRow(Grid row, TextBlock key, TextBlock value, bool stacked)
    {
        if (stacked)
        {
            row.ColumnDefinitions = new ColumnDefinitions("*");
            row.RowDefinitions = new RowDefinitions("Auto,Auto");
            Grid.SetColumn(key, 0);
            Grid.SetRow(key, 0);
            Grid.SetColumn(value, 0);
            Grid.SetRow(value, 1);
            key.HorizontalAlignment = HorizontalAlignment.Left;
            value.HorizontalAlignment = HorizontalAlignment.Left;
        }
        else
        {
            row.ColumnDefinitions = new ColumnDefinitions("*,Auto");
            row.RowDefinitions = new RowDefinitions("Auto");
            Grid.SetColumn(key, 0);
            Grid.SetRow(key, 0);
            Grid.SetColumn(value, 1);
            Grid.SetRow(value, 0);
            key.HorizontalAlignment = HorizontalAlignment.Left;
            value.HorizontalAlignment = HorizontalAlignment.Right;
        }
    }
}
