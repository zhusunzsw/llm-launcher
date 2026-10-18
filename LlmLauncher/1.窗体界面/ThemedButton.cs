using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace LlmLauncher;

/// <summary>带自绘描边的扁平按钮（主窗 / 测速窗共用）。
/// 为什么必须自绘（UI 评审 S3，实测 125% DPI PrintWindow 取像素）：
/// Program.cs 的 Application.SetColorMode(Dark) 会接管 FlatStyle.Flat 按钮的边框绘制，
/// FlatAppearance.BorderColor 被静默忽略 —— 三个 token（StartBd / StopBd / BorderStrong）一个都没上屏，
/// 边框像素恒为系统亮灰 #9b9b9b：一套深色皮肤上每一颗按钮都镶着一条浅灰边。
/// 在 base.OnPaint 之后把那一圈重新画掉是唯一可靠的做法（悬停/按下仍由调用方改 BackColor，
/// 系统同样接管了 FlatAppearance.MouseOverBackColor）。</summary>
internal sealed class ThemedButton : Button
{
    /// <summary>描边色。留空则不画 —— 色值由各窗体的调色板给，本类不复制 token。
    /// DesignerSerializationVisibility.Hidden：本类不在设计器里用，不加这条 WinForms 分析器报 WFO1000
    /// （警告在本工程即错误）。</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Color Rim { get; set; } = Color.Empty;

    /// <summary>BorderSize 归零：系统那圈边框不止在客户区外缘，还会往内 1px 再压一条 #9b9b9b 亮线
    /// （125% DPI 实测 x=1195：y=883 是本色、y=884 仍是 #9b9b9b）。交给系统画就永远差一条，
    /// 索性让它一条都不画，边框完全由下面的 Rim 负责。</summary>
    public ThemedButton() => FlatAppearance.BorderSize = 0;


    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Rim.IsEmpty) return;
        using var pen = new Pen(Rim);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);   // 覆盖系统画的那圈亮灰
    }
}
