using System;
using Avalonia.Controls;
using TKCode.Arc;
using LlmLauncher.ViewModels;

namespace LlmLauncher.Views;

/// <summary>AV-07 测速窗。生命周期归自己：关闭时先征求运行中的停止确认，失效重建由 VM 的 RunChanged 处理。</summary>
public partial class BenchView : ArcWindow
{
    private readonly BenchViewModel _vm;
    private bool _closeConfirmed;

    // 设计器 / XAML 预览用；运行时由 MainViewModel 注入共享的 VM。
    public BenchView()
    {
        InitializeComponent();
        _vm = null!;
    }

    internal BenchView(BenchViewModel vm) : this()
    {
        _vm = vm;
        _vm.Attach(this);
        DataContext = vm;
        Closing += OnClosing;
        Closed += OnClosed;
        vm.CloseRequested += OnCloseRequested;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _vm.CloseRequested -= OnCloseRequested;
        _vm.Dispose();
    }

    /// <summary>VM 主动请求关窗（换会话重建路径）：跳过运行确认，先 MarkClosing 再 Close。</summary>
    private void OnCloseRequested()
    {
        _closeConfirmed = true;
        _vm.MarkClosing();
        Close();
    }

    internal BenchViewModel ViewModel => _vm;

    /// <summary>Arc Table 只有 SelectedItems（无 SelectedItem）：取首项模拟旧版单行选中。</summary>
    private void OnTableSelectionChanged(object? sender, DataTableSelectionChangedEventArgs e)
    {
        if (e.SelectedItems is not null) _vm.OnSelectionChanged(e.SelectedItems);
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeConfirmed) { _vm.MarkClosing(); return; }
        e.Cancel = true;
        if (!await _vm.ConfirmCloseAsync()) return;
        _closeConfirmed = true;
        _vm.MarkClosing();
        Close();
    }
}
