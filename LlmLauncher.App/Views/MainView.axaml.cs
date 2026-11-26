using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LlmLauncher.Core;
using LlmLauncher.ViewModels;

namespace LlmLauncher.Views;

public partial class MainView : UserControl
{
    private MainViewModel? _vm;
    private bool _wired;
    private bool? _prepareNarrow;
    private bool? _compactHeader;

    public MainView()
    {
        InitializeComponent();
        SizeChanged += OnSizeChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>由 MainWindow 注入 VM；Loaded 后再触发首次扫描，确保 Owner 视觉树已就绪。</summary>
    internal void Initialize(MainViewModel vm)
    {
        _vm = vm;
        vm.PropertyChanged += OnVmPropertyChanged;
        DataContext = vm;
        vm.Dialogs.Attach(this);
        vm.Dialogs.RegisterEnvironmentDialog(EnvDialogHost);
        UpdateResponsiveLayout(Bounds.Width);
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (!_wired)
        {
            _wired = true;
            _vm.ScrollRequested += OnScrollRequested;
            _vm.NextErrorRequested += OnNextErrorRequested;
            LogBox.AddHandler(PointerWheelChangedEvent, OnLogWheel, RoutingStrategies.Bubble);
        }
        try { _vm.Initialize(this); }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        if (!_wired) return;
        _wired = false;
        if (_vm is not null)
        {
            _vm.ScrollRequested -= OnScrollRequested;
            _vm.NextErrorRequested -= OnNextErrorRequested;
            _vm.PropertyChanged -= OnVmPropertyChanged;
        }
        LogBox.RemoveHandler(PointerWheelChangedEvent, OnLogWheel);
    }

    private void OnSizeChanged(object? sender, SizeChangedEventArgs e)
        => UpdateResponsiveLayout(e.NewSize.Width);

    /// <summary>栏底两行小字：窄窗收起，侧栏折叠时也收起（否则 52 DIP 里会折成竖排单字）。</summary>
    private void UpdateModeMeta()
        => ModeMeta.IsVisible = _compactHeader != true && (_vm?.IsRailExpanded ?? true);

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsRailExpanded)) UpdateModeMeta();
    }

    private void UpdateResponsiveLayout(double width)
    {
        if (width <= 0) return;
        var compactHeader = width < 1180;
        if (_compactHeader != compactHeader)
        {
            _compactHeader = compactHeader;
            WebActionLabel.IsVisible = !compactHeader;
            UpdateModeMeta();
            WebAction.Width = compactHeader ? 34 : double.NaN;
            WebAction.Padding = compactHeader ? new Thickness(8) : new Thickness(12, 0);
        }

        var narrow = width > 0 && width < 980;
        if (_prepareNarrow == narrow) return;
        _prepareNarrow = narrow;

        if (narrow)
        {
            PrepareLayout.ColumnDefinitions = new ColumnDefinitions("*");
            PrepareLayout.RowDefinitions = new RowDefinitions("Auto,Auto");
            Grid.SetColumn(SummaryPane, 0);
            Grid.SetRow(SummaryPane, 1);
            SummaryPane.BorderThickness = new Thickness(0, 1, 0, 0);

            RunWorkspace.ColumnDefinitions = new ColumnDefinitions("*");
            RunWorkspace.RowDefinitions = new RowDefinitions("Auto,*");
            Grid.SetRow(CompactSessionBar, 0);
            Grid.SetColumn(CompactSessionBar, 0);
            Grid.SetRow(LogPanel, 1);
            Grid.SetColumn(LogPanel, 0);
            CompactSessionBar.IsVisible = true;
            SessionPanel.IsVisible = false;
            CompactSessionBar.Margin = new Thickness(0, 0, 0, 8);
        }
        else
        {
            PrepareLayout.ColumnDefinitions = new ColumnDefinitions("*,360");
            PrepareLayout.RowDefinitions = new RowDefinitions("*");
            Grid.SetColumn(SummaryPane, 1);
            Grid.SetRow(SummaryPane, 0);
            SummaryPane.BorderThickness = new Thickness(1, 0, 0, 0);

            RunWorkspace.ColumnDefinitions = new ColumnDefinitions("*,264");
            RunWorkspace.RowDefinitions = new RowDefinitions("*");
            Grid.SetRow(LogPanel, 0);
            Grid.SetColumn(LogPanel, 0);
            CompactSessionBar.IsVisible = false;
            SessionPanel.IsVisible = true;
            CompactSessionBar.Margin = default;
        }
    }

    private void OnScrollRequested()
    {
        if (_vm is null || !_wired) return;
        try
        {
            if (_vm.AutoScroll && _vm.LogLines.Count > 0)
                LogBox.ScrollIntoView(_vm.LogLines[_vm.LogLines.Count - 1]);
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private void OnNextErrorRequested() => FindNextError();

    private void FindNextError()
    {
        if (_vm is null || _vm.LogLines.Count == 0)
        {
            _vm?.SetStatus("当前日志中没有错误");
            return;
        }

        var lines = _vm.LogLines;
        var start = Math.Max(0, LogBox.SelectedIndex + 1);
        for (var i = 0; i < lines.Count; i++)
        {
            var index = (start + i) % lines.Count;
            if (lines[index].Level != EngineLogLevel.Error) continue;
            LogBox.SelectedIndex = index;
            LogBox.ScrollIntoView(lines[index]);
            _vm.SetStatus("已定位下一条错误");
            return;
        }
        _vm.SetStatus("当前日志中没有错误");
    }

    /// <summary>日志向上滚动 → 自动暂停自动滚动；用户再次打开开关才恢复。</summary>
    private void OnLogWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_vm is not null && _vm.AutoScroll && e.Delta.Y > 0)
            _vm.AutoScroll = false;
    }

}
