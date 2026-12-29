using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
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
        ModelCardsHost.AddHandler(KeyDownEvent, OnModelCardsKeyDown, RoutingStrategies.Tunnel);
        DragDrop.SetAllowDrop(PrepareScrollViewer, true);
        PrepareScrollViewer.AddHandler(DragDrop.DragOverEvent, OnPrepareDragOver);
        PrepareScrollViewer.AddHandler(DragDrop.DropEvent, OnPrepareDrop);
        SizeChanged += OnSizeChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>由 MainWindow 注入 VM；Loaded 后再触发首次扫描，确保 Owner 视觉树已就绪。</summary>
    internal void Initialize(MainViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        vm.Dialogs.Attach(this);
        vm.Dialogs.RegisterEnvironmentDialog(EnvDialogHost);
        vm.Dialogs.RegisterDirectoryDialog(DirectoryDialogHost);
        vm.Dialogs.RegisterElectricityDialog(ElectricityDialogHost);
        vm.Dialogs.RegisterLoggingSettingsDialog(LoggingSettingsDialogHost);
        vm.Dialogs.RegisterEngineDialog(EngineDialogHost);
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
            _vm.FocusParamRequested += OnFocusParamRequested;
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
            _vm.FocusParamRequested -= OnFocusParamRequested;
        }
        LogBox.RemoveHandler(PointerWheelChangedEvent, OnLogWheel);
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
            WebActionLabel.IsVisible = !compactHeader;
            WebAction.Width = compactHeader ? 40 : double.NaN;
            WebAction.Padding = compactHeader ? new Thickness(0) : new Thickness(16, 0);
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
            SummaryPane.BorderThickness = new Thickness(1);

            RunWorkspace.ColumnDefinitions = new ColumnDefinitions("*");
            RunWorkspace.RowDefinitions = new RowDefinitions("Auto,*");
            RunWorkspace.ColumnSpacing = 0;
            RunWorkspace.RowSpacing = 8;
            Grid.SetRow(CompactSessionBar, 0);
            Grid.SetColumn(CompactSessionBar, 0);
            Grid.SetRow(LogPanel, 1);
            Grid.SetColumn(LogPanel, 0);
            CompactSessionBar.IsVisible = true;
            RunSideStack.IsVisible = false;
            CompactSessionBar.Margin = new Thickness(0, 0, 0, 0);
        }
        else
        {
            PrepareLayout.ColumnDefinitions = new ColumnDefinitions("*,366");
            PrepareLayout.RowDefinitions = new RowDefinitions("*");
            Grid.SetColumn(SummaryPane, 1);
            Grid.SetRow(SummaryPane, 0);
            SummaryPane.BorderThickness = new Thickness(1);

            RunWorkspace.ColumnDefinitions = new ColumnDefinitions("*,292");
            RunWorkspace.RowDefinitions = new RowDefinitions("*");
            RunWorkspace.ColumnSpacing = 14;
            RunWorkspace.RowSpacing = 0;
            Grid.SetRow(LogPanel, 0);
            Grid.SetColumn(LogPanel, 0);
            Grid.SetRow(RunSideStack, 0);
            Grid.SetColumn(RunSideStack, 1);
            CompactSessionBar.IsVisible = false;
            RunSideStack.IsVisible = true;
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

    /// <summary>模型卡自绘模板后补回单选组的方向键移动：同一组内循环并立即切换选择。</summary>
    private void OnModelCardsKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End)) return;
        var radios = ModelCardsHost.GetVisualDescendants().OfType<RadioButton>().ToList();
        if (radios.Count == 0) return;
        var current = radios.FindIndex(r => r.IsFocused);
        if (current < 0) return;
        var next = e.Key switch
        {
            Key.Home => 0,
            Key.End => radios.Count - 1,
            Key.Left or Key.Up => (current - 1 + radios.Count) % radios.Count,
            _ => (current + 1) % radios.Count,
        };
        if (next != current)
        {
            radios[next].IsChecked = true;
            radios[next].Focus();
        }
        e.Handled = true;
    }

    private void OnFocusParamRequested()
    {
        if (_vm is null || !_wired) return;
        ParamPresetSelect.BringIntoView();
        ParamPresetSelect.Focus();
    }

    private void OnPrepareDragOver(object? sender, DragEventArgs e)
    {
        var files = e.DataTransfer?.TryGetFiles();
        e.DragEffects = files is { Length: > 0 } && _vm is { CanImportModel: true }
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnPrepareDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_vm is null) return;
        var files = e.DataTransfer?.TryGetFiles();
        if (files is not { Length: > 0 }) return;
        var paths = files
            .Select(f => f.TryGetLocalPath())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!)
            .ToArray();
        if (paths.Length > 0) _ = _vm.ImportDroppedModelsAsync(paths);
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
        _vm.SetStatus(_vm.HasTrimmedErrors
            ? "更早的错误已滚出窗口（界面只保留最近 2000 行）"
            : "当前日志中没有错误");
    }

    /// <summary>日志向上滚动 → 自动暂停自动滚动；用户再次打开开关才恢复。</summary>
    private void OnLogWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_vm is not null && _vm.AutoScroll && e.Delta.Y > 0)
            _vm.AutoScroll = false;
    }

}
