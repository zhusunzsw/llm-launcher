using System.Drawing;
using System.Windows.Forms;

namespace LlmLauncher;

/// <summary>EnvDialog 的界面层：控件字段与 InitializeComponent（纯布局，无配色常量）。
/// 功能层（Parse / Edit / 保存校验）全在 EnvDialog.cs —— 与 MainForm 同构。
/// 本窗体不做深色适配：靠 Program 的 SetColorMode(Dark) 自动接管，别在这里加主题色。</summary>
partial class EnvDialog
{
    private System.ComponentModel.IContainer components = null;

    private TextBox _box;
    private Label   _hint;
    private Panel   _buttons;
    private Button  _ok;
    private Button  _cancel;

    protected override void Dispose(bool disposing)
    {
        if (disposing && (components != null))
            components.Dispose();
        base.Dispose(disposing);
    }

    private void InitializeComponent()
    {
        SuspendLayout();

        // ── 窗体 ──（Text 带模型名，放在功能层构造里设）
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        ClientSize = new Size(620, 400);

        _box = new TextBox
        {
            Multiline = true, Dock = DockStyle.Fill,
            ScrollBars = ScrollBars.Both, WordWrap = false,
            Font = new Font("Consolas", 10F),
        };

        _hint = new Label
        {
            Dock = DockStyle.Top, Height = 30,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(16, 10, 0, 0),
            Text = "每行一条：变量名=值（等效于调起前 set）。空行与 # 开头行忽略。",
        };

        // 按钮尺寸对齐主窗（主操作 32 高）：原先 88×30 / 76×30 是另一套，
        // 从主窗点「环境变量」弹出的框按钮高矮与主窗不一致。
        _buttons = new Panel { Dock = DockStyle.Bottom, Height = 48 };
        _ok     = new Button { Text = "保存", Width = 96, Height = 32 };
        _cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Width = 76, Height = 32 };
        _ok.Location     = new Point(ClientSize.Width - 12 - 96, 8);
        _cancel.Location = new Point(_ok.Left - 8 - 76, 8);
        _buttons.Controls.Add(_ok);
        _buttons.Controls.Add(_cancel);

        Controls.Add(_box);       // Fill 先加
        Controls.Add(_buttons);   // Bottom
        Controls.Add(_hint);      // Top
        AcceptButton = _ok;
        CancelButton = _cancel;

        ResumeLayout(false);
    }
}
