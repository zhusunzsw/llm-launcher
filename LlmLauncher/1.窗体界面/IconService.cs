using System;
using System.Drawing;
using System.Reflection;

namespace LlmLauncher;

/// <summary>应用与托盘图标：从**嵌入资源**加载（.ico 打进 exe），不依赖 exe 目录旁的文件 ——
/// 图标源文件在 LlmLauncher/Assets/Icons/，构建时经 csproj 的 EmbeddedResource 打进来。
/// 静态字段只加载一次：Icon 持有 GDI 句柄，每次 new 一个都是泄漏（托盘切换由 SetDot 换引用，不换实例）。</summary>
static class IconService
{
    // 任务栏/Alt-Tab 取大图，托盘取小图：同一 .ico 按各自目标尺寸挑帧，避免 GDI 拉伸发糊。
    // 32 是任务栏图标的标称尺寸（app.ico 里有 16/24/32/48/64/128/256 帧，高 DPI 下 Windows 自行就近取）。
    public static readonly Icon App       = Load("app.ico", new Size(32, 32));
    public static readonly Icon TrayIdle  = Load("tray-idle.ico");   // 灰环   = 未运行
    public static readonly Icon TrayRun   = Load("tray-run.ico");    // 绿实心 = 运行中
    public static readonly Icon TrayWarn  = Load("tray-warn.ico");   // 黄实心 = 启动中
    public static readonly Icon TrayError = Load("tray-error.ico");  // 红叉   = 启动失败 / 引擎异常退出

    private static Icon Load(string name, Size? bigFrame = null)
    {
        var asm = Assembly.GetExecutingAssembly();
        using var s = asm.GetManifestResourceStream("LlmLauncher.Assets.Icons." + name)
            ?? throw new InvalidOperationException("缺少图标资源：Assets/Icons/" + name);
        // 不带尺寸 = 按系统小图标尺寸挑 .ico 里最接近的帧（高 DPI 托盘自动取 32px 帧，不糊）。
        return bigFrame is { } sz ? new Icon(s, sz) : new Icon(s);
    }
}
