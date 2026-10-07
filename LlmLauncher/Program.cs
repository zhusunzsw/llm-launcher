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
        // 深色主题：让「由系统绘制、WinForms 改不动」的那几处跟着走深色 ——
        // DropDownList 下拉框（不加这行恒为白底 #fdfdfd）、RichTextBox 滚动条（恒为浅灰 #f0f0f0）、
        // 窗口标题栏、MessageBox。不加的话这几块是界面上最亮的像素，像皮肤没加载完。
        // 必须在创建任何窗口/控件之前调用。
        // 副作用（实测）：开启后所有 FlatStyle 按钮的描边改由系统深色渲染接管，
        // 显式的 FlatAppearance.BorderColor 会被忽略（#2ea043→#9b9b9b、#96423a→#373737）；
        // BackColor / ForeColor 不受影响。换配色前先看这条注释。
        Application.SetColorMode(SystemColorMode.Dark);
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm());
    }
}
