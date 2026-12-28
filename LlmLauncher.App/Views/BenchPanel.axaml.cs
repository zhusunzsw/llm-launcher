using Avalonia;
using Avalonia.Controls;

namespace LlmLauncher.Views;

/// <summary>EM-01 测速面板（主窗内嵌）。窗口与关闭确认归 MainViewModel；行选择通过 ListBox.SelectedItem 绑定回 VM。</summary>
public partial class BenchPanel : UserControl
{
    private bool? _narrow;

    public BenchPanel()
    {
        InitializeComponent();
        SizeChanged += OnSizeChanged;
    }

    /// <summary>窄窗（面板宽 &lt;900，约窗口 &lt;980）：结果表与详情上下堆叠、各给固定高度；宽窗恢复左右两列。</summary>
    private void OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0) return;
        var narrow = e.NewSize.Width < 900;
        if (_narrow == narrow) return;
        _narrow = narrow;
        if (narrow)
        {
            ResultsLayout.ColumnDefinitions = new ColumnDefinitions("*");
            ResultsLayout.RowDefinitions = new RowDefinitions("Auto,Auto");
            ResultsLayout.ColumnSpacing = 0;
            ResultsLayout.RowSpacing = 12;
            ResultsLayout.Height = double.NaN;
            Grid.SetColumn(ResultsTableCard, 0);
            Grid.SetRow(ResultsTableCard, 0);
            Grid.SetColumn(ResultsDetailCard, 0);
            Grid.SetRow(ResultsDetailCard, 1);
            ResultsTableCard.Height = 420;
            ResultsDetailCard.Height = 536;
        }
        else
        {
            ResultsLayout.ColumnDefinitions = new ColumnDefinitions("1.48*,0.92*");
            ResultsLayout.RowDefinitions = new RowDefinitions("*");
            ResultsLayout.ColumnSpacing = 12;
            ResultsLayout.RowSpacing = 0;
            ResultsLayout.Height = 536;
            Grid.SetColumn(ResultsTableCard, 0);
            Grid.SetRow(ResultsTableCard, 0);
            Grid.SetColumn(ResultsDetailCard, 1);
            Grid.SetRow(ResultsDetailCard, 0);
            ResultsTableCard.Height = double.NaN;
            ResultsDetailCard.Height = double.NaN;
        }
    }
}
