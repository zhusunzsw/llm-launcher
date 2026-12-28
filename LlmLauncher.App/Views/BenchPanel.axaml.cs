using Avalonia.Controls;

namespace LlmLauncher.Views;

/// <summary>EM-01 测速面板（主窗内嵌）。窗口与关闭确认归 MainViewModel；行选择通过 ListBox.SelectedItem 绑定回 VM。</summary>
public partial class BenchPanel : UserControl
{
    public BenchPanel() => InitializeComponent();
}
