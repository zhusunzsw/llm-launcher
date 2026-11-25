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
    }

    /// <summary>由 MainWindow 注入 VM；Loaded 后再触发首次扫描，确保 Owner 视觉树已就绪。</summary>
    internal void Initialize(MainViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        vm.ScrollRequested += OnScrollRequested;
        vm.FocusLogFindRequested += OnFocusLogFind;
        vm.FindNextRequested += OnFindNextRequested;
        vm.NextErrorRequested += OnNextErrorRequested;
        vm.Dialogs.Attach(this);
        vm.Dialogs.RegisterEnvironmentDialog(EnvDialogHost);
        ToolTip.SetTip(ConfigWarningsButton,
            vm.WarningCount == 0 ? "没有配置警告" : vm.ConfigWarningsText);
        LogBox.AddHandler(PointerWheelChangedEvent, OnLogWheel, RoutingStrategies.Bubble);
        UpdateResponsiveLayout(Bounds.Width);
        _wired = true;
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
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
            _vm.FocusLogFindRequested -= OnFocusLogFind;
            _vm.FindNextRequested -= OnFindNextRequested;
            _vm.NextErrorRequested -= OnNextErrorRequested;
        }
        Loaded -= OnLoaded;
        Unloaded -= OnUnloaded;
        LogBox.RemoveHandler(PointerWheelChangedEvent, OnLogWheel);
        SizeChanged -= OnSizeChanged;
    }

    private void OnSizeChanged(object? sender, SizeChangedEventArgs e)
        => UpdateResponsiveLayout(e.NewSize.Width);

    private void UpdateResponsiveLayout(double width)
    {
        if (width <= 0) return;
        var compactHeader = width < 1180;
        if (_compactHeader != compactHeader)
        {
            _compactHeader = compactHeader;
            MonitorActionLabel.IsVisible = !compactHeader;
            BenchActionLabel.IsVisible = !compactHeader;
            WebActionLabel.IsVisible = !compactHeader;
            ModeMeta.IsVisible = !compactHeader;
            MonitorAction.Width = compactHeader ? 34 : double.NaN;
            BenchAction.Width = compactHeader ? 34 : double.NaN;
            WebAction.Width = compactHeader ? 34 : double.NaN;
            MonitorAction.Padding = compactHeader ? new Thickness(8) : new Thickness(12, 0);
            BenchAction.Padding = compactHeader ? new Thickness(8) : new Thickness(12, 0);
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

    private void OnFocusLogFind()
    {
        LogFindBox.Focus();
        LogFindBox.SelectAll();
    }

    private void OnFindNextRequested() => FindNextLog();
    private void OnNextErrorRequested() => FindNextError();

    /// <summary>从当前选中行的末尾（SelectedIndex + 1）开始找，不区分大小写、到末尾回绕。</summary>
    private void FindNextLog()
    {
        if (_vm is null) return;
        var needle = LogFindBox.Text ?? string.Empty;
        if (needle.Length == 0) return;
        var lines = _vm.LogLines;

        var start = Math.Max(0, LogBox.SelectedIndex + 1);
        var at = -1;
        for (var i = 0; i < lines.Count; i++)
        {
            var index = (start + i) % lines.Count;
            if (lines[index].Text.Contains(needle, StringComparison.OrdinalIgnoreCase)) { at = index; break; }
        }
        if (at < 0)
        {
            _vm.SetStatus($"日志中未找到「{needle}」", true);
            return;
        }
        LogBox.SelectedIndex = at;
        LogBox.ScrollIntoView(lines[at]);
        _vm.SetStatus($"已定位「{needle}」");
    }

    private void OnLogFindKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        FindNextLog();
        e.Handled = true;
    }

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
