using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LlmLauncher.ViewModels;

namespace LlmLauncher.Views;

public partial class MainView : UserControl
{
    private MainViewModel? _vm;
    private bool _wired;

    public MainView()
    {
        InitializeComponent();
        PointerPressed += OnBlankPointerPressed;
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
        vm.Dialogs.Attach(this);
        vm.Dialogs.RegisterEnvironmentDialog(EnvDialogHost);
        ToolTip.SetTip(ConfigWarningsButton,
            vm.WarningCount == 0 ? "没有配置警告" : vm.ConfigWarningsText);
        LogBox.AddHandler(PointerWheelChangedEvent, OnLogWheel, RoutingStrategies.Bubble);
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
        }
        Loaded -= OnLoaded;
        Unloaded -= OnUnloaded;
        LogBox.RemoveHandler(PointerWheelChangedEvent, OnLogWheel);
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

    /// <summary>日志向上滚动 → 自动暂停自动滚动；用户再次打开开关才恢复。</summary>
    private void OnLogWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_vm is not null && _vm.AutoScroll && e.Delta.Y > 0)
            _vm.AutoScroll = false;
    }

    /// <summary>选中引擎 chip：立即收起弹层（Command 负责实际切换，收起是纯视图行为，不依赖命令解析）。</summary>
    private void OnEngineChipClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        _vm.IsEngineListOpen = false;
        if ((sender as Control)?.DataContext is EngineChoice choice && choice.Command.CanExecute(choice.Name))
            choice.Command.Execute(choice.Name);
    }

    /// <summary>参数档 chip：直接执行 DataContext 上的命令（弹层内 Command 绑定不可靠），并收起弹层。</summary>
    private void OnPresetChipClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if ((sender as Control)?.DataContext is PresetChoice choice && choice.Command.CanExecute(choice.Tag))
            choice.Command.Execute(choice.Tag);
        _vm.IsPresetListOpen = false;
    }

    /// <summary>最近使用 chip：直接执行命令并收起弹层。</summary>
    private void OnRecentChipClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if ((sender as Control)?.DataContext is RecentChoice choice && choice.Command.CanExecute(null))
            choice.Command.Execute(null);
        _vm.IsRecentListOpen = false;
    }

    /// <summary>点空白处收起三个弹层。</summary>
    private void OnBlankPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null) return;
        var src = e.Source as Control;
        bool IsInside(string name) => src is not null && (ReferenceEquals(src, this.FindControl<Control>(name)) || IsDescendantOf(src, name));
        // 点三个 trigger 本身时不能关弹层：本处理器在冒泡阶段执行，晚于 ToggleButton 的切换。
        if (IsInside("EngineTrigger") || IsInside("PresetTrigger") || IsInside("RecentTrigger")) return;
        if (!IsInside("EnginePopup") && !IsInside("PresetPopup") && !IsInside("RecentPopup"))
        {
            _vm.IsEngineListOpen = false;
            _vm.IsPresetListOpen = false;
            _vm.IsRecentListOpen = false;
        }
    }

    private bool IsDescendantOf(Control control, string ancestorName)
    {
        var ancestor = this.FindControl<Control>(ancestorName);
        for (Control? p = control; p is not null; p = p.Parent as Control)
            if (ReferenceEquals(p, ancestor)) return true;
        return false;
    }
}
