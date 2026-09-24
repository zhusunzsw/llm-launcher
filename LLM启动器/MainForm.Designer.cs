using System.Drawing;
using System.Windows.Forms;

namespace LLM启动器;

partial class MainForm
{
    private System.ComponentModel.IContainer components = null;

    private Button        RefreshBtn;
    private ComboBox      EngineCb;
    private ComboBox      ModelCb;
    private RichTextBox   ParamBox;
    private Button        StartBtn;
    private Button        StopBtn;
    private RichTextBox   LogBox;
    private Label         StatusLbl;

    protected override void Dispose(bool disposing)
    {
        if (disposing && (components != null))
            components.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>四区布局：① 引擎 ② 模型 ③ 参数 ④ 操作 + 日志（§9.1）。</summary>
    private void InitializeComponent()
    {
        // ── 顶部区域（① 引擎 / ② 模型 / ③ 参数）──────────────
        var topPanel = new Panel { Dock = DockStyle.Top, Height = 190 };

        var lblEngine = new Label { Text = "引擎", AutoSize = true, Location = new Point(12, 16) };
        this.EngineCb = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Location = new Point(80, 12),
            Width = 340,
            Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
        };
        this.RefreshBtn = new Button
        {
            Text = "重新扫描",
            Location = new Point(430, 10),
            Width = 80,
            Anchor = AnchorStyles.Left | AnchorStyles.Top,
        };

        var lblModel = new Label { Text = "模型", AutoSize = true, Location = new Point(12, 48) };
        this.ModelCb = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Location = new Point(80, 44),
            Width = 430,
            Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
        };

        var lblParam = new Label { Text = "参数", AutoSize = true, Location = new Point(12, 76) };
        this.ParamBox = new RichTextBox
        {
            ReadOnly = true,
            WordWrap = true,
            Location = new Point(12, 95),
            Width = 700,
            Height = 85,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Font = new System.Drawing.Font("Consolas", 9F),
        };

        topPanel.Controls.Add(lblEngine);
        topPanel.Controls.Add(this.EngineCb);
        topPanel.Controls.Add(this.RefreshBtn);
        topPanel.Controls.Add(lblModel);
        topPanel.Controls.Add(this.ModelCb);
        topPanel.Controls.Add(lblParam);
        topPanel.Controls.Add(this.ParamBox);

        // ── 底部区域（④ 操作）──────────────────────────────────
        var bottomPanel = new Panel { Dock = DockStyle.Bottom, Height = 40 };

        this.StartBtn = new Button { Text = "启动", Location = new Point(12, 8), Width = 80 };
        this.StopBtn = new Button { Text = "停止", Location = new Point(100, 8), Width = 80, Enabled = false };
        this.StatusLbl = new Label
        {
            AutoSize = true,
            Location = new Point(195, 14),
            Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right,
        };

        bottomPanel.Controls.Add(this.StartBtn);
        bottomPanel.Controls.Add(this.StopBtn);
        bottomPanel.Controls.Add(this.StatusLbl);

        // ── 日志（Fill）────────────────────────────────────────
        this.LogBox = new RichTextBox
        {
            ReadOnly = true,
            WordWrap = false,
            Dock = DockStyle.Fill,
            Font = new System.Drawing.Font("Consolas", 9F),
        };

        // ── 窗体 ───────────────────────────────────────────────
        this.SuspendLayout();
        this.ClientSize = new System.Drawing.Size(740, 520);
        this.Controls.Add(this.LogBox);
        this.Controls.Add(topPanel);
        this.Controls.Add(bottomPanel);
        this.Name = "MainForm";
        this.Text = "本地大模型启动器";
        this.ResumeLayout(false);
        this.PerformLayout();
    }
}
