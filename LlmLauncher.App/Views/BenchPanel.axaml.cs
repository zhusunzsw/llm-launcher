using Avalonia.Controls;
using LlmLauncher.ViewModels;
using TKCode.Arc;

namespace LlmLauncher.Views;

/// <summary>EM-01 测速面板（主窗内嵌）。窗口与关闭确认归 MainViewModel；面板只把选中行回传给 VM。</summary>
public partial class BenchPanel : UserControl
{
    public BenchPanel() => InitializeComponent();

    /// <summary>Arc Table 只有 SelectedItems（无 SelectedItem）：取首项模拟单行选中。</summary>
    private void OnTableSelectionChanged(object? sender, DataTableSelectionChangedEventArgs e)
    {
        if (DataContext is BenchViewModel vm && e.SelectedItems is not null)
            vm.OnSelectionChanged(e.SelectedItems);
    }
}
