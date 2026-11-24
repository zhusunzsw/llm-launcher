using Avalonia.Controls;

namespace LlmLauncher;

public partial class MainWindow : Window
{
    private bool _exitRequested;   // 仅托盘「退出」置 true；点 X 只隐藏到托盘

    public MainWindow()
    {
        InitializeComponent();
        Closing += OnClosing;
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_exitRequested) return;   // 真退出，放行
        e.Cancel = true;
        Hide();                       // 关窗 = 缩进托盘，进程继续活
    }

    /// <summary>从托盘 / 单实例唤醒拿回主窗；可重复调用。</summary>
    internal void ShowFromTray()
    {
        if (_exitRequested) return;
        if (!IsVisible) Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>托盘「退出」：打关闭守门，让 Closing 放行。</summary>
    internal void OnExit()
    {
        _exitRequested = true;
        Close();
    }
}
