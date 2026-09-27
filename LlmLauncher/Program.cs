using System;
using System.Windows.Forms;

namespace LlmLauncher;

static class Program
{
    [STAThread]
    static void Main()
    {
        // 高分屏（125% / 150% / 多显示器）下，若进程 DPI 不感知，
        // Windows 会把整窗按位图拉伸 → 界面发糊。
        // 声明 PerMonitorV2：WinForms 按当前显示器 DPI 原生渲染，并由 AutoScaleMode.Dpi 缩放布局。
        // 必须在创建任何窗口之前调用。
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm());
    }
}
