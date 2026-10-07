using System.Drawing;
using System.Windows.Forms;

namespace LlmLauncher;

partial class MainForm
{
    private System.ComponentModel.IContainer components = null;

    // 控件（命名与旧版保持兼容：RefreshBtn / EngineCb / ModelCb / ParamBox / StartBtn / StopBtn / LogBox / StatusLbl）
    private Button        RefreshBtn;
    private ComboBox      EngineCb;
    private ComboBox      ModelCb;
    private RichTextBox   ParamBox;
    private Button        StartBtn;
    private Button        StopBtn;
    private RichTextBox   LogBox;
    private Label         StatusLbl;

    // 新版布局新增
    private Panel         TopPanel;
    private Panel         SelectPanel;
    private Panel         CmdPanel;
    private Panel         LogPanel;
    private Panel         LogHead;
    private Panel         BottomPanel;
    private Button        CopyBtn;
    private Button        OpenParamBtn;
    private Button        EnvBtn;
    private Button        ClearLogBtn;
    private Label         BrandDot;
    private Label         BrandLbl;
    private Label         EngineLbl;
    private Label         ModelLbl;
    private Label         CmdTitleLbl;
    private Label         NoteLbl;
    private Label         LogTitleLbl;
    private Label         StatusDot;

    protected override void Dispose(bool disposing)
    {
        if (disposing && (components != null))
            components.Dispose();
        base.Dispose(disposing);
    }

    // 主题色（对应 UI原型-B方案v2.html）
    private static readonly Color FormBg   = Color.FromArgb(16, 19, 24);    // #101318
    private static readonly Color Surface  = Color.FromArgb(23, 27, 34);    // #171b22
    private static readonly Color Well     = Color.FromArgb(18, 21, 28);    // #12151c
    private static readonly Color BorderC  = Color.FromArgb(42, 48, 59);    // #2a303b
    private static readonly Color TextC    = Color.FromArgb(214, 219, 227); // #d6dbe3
    private static readonly Color DimC     = Color.FromArgb(139, 148, 163); // #8b94a3
    private static readonly Color GreenC   = Color.FromArgb(63, 185, 80);   // #3fb950
    private static readonly Color StartBg  = Color.FromArgb(35, 134, 54);   // #238636
    private static readonly Color StartBd  = Color.FromArgb(46, 160, 67);   // #2ea043
    private static readonly Color RedC     = Color.FromArgb(248, 81, 73);   // #f85149
    private static readonly Color StopBd   = Color.FromArgb(150, 66, 58);

    /// <summary>布局：① 顶栏（品牌 + 重新扫描）② 引擎/模型下拉 ③ 启动命令（加大，可滚动）④ 日志 ⑤ 底栏（状态 + 停止/启动服务）。
    /// 文字类控件（Label）的 Y：与同一行里「有边框控件内的文字」按笔画光学中心对齐来定，不是按控件框居中——
    /// 按钮/下拉的文字在框内本身就偏下 2~3px（125% DPI 实测），所以标签 Y 要比「(行高-标签高)/2」再大 2px。</summary>
    private void InitializeComponent()
    {
        this.SuspendLayout();

        // ────────── 顶栏 ──────────
        TopPanel = new Panel { Dock = DockStyle.Top, Size = new Size(1020, 52), BackColor = FormBg };
        BrandDot = new Label { Text = "●", AutoSize = true, Location = new Point(18, 15), ForeColor = GreenC, Font = new Font("Microsoft YaHei UI", 10F) };
        BrandLbl = new Label { Text = "本地大模型启动器", AutoSize = true, Location = new Point(38, 14), ForeColor = TextC, Font = new Font("Microsoft YaHei UI", 11.5F, FontStyle.Bold) };
        RefreshBtn = MakeGhostButton("重新扫描", 96);
        RefreshBtn.Location = new Point(1020 - 16 - 96, 11);
        RefreshBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;   // 随窗口宽度贴右，避免缩窗后被挤出可视区

        // ────────── 引擎 / 模型下拉行 ──────────
        SelectPanel = new Panel { Dock = DockStyle.Top, Size = new Size(1020, 64), BackColor = FormBg };
        EngineLbl = new Label { Text = "引擎", AutoSize = true, Location = new Point(18, 26), ForeColor = DimC };
        EngineCb = MakeDarkCombo();
        EngineCb.Location = new Point(72, 21);
        EngineCb.Width = 220;
        ModelLbl = new Label { Text = "模型", AutoSize = true, Location = new Point(314, 26), ForeColor = DimC };
        ModelCb = MakeDarkCombo();
        ModelCb.Location = new Point(368, 21);
        ModelCb.Width = 1020 - 368 - 16;
        ModelCb.Anchor = AnchorStyles.Left | AnchorStyles.Right;

        // ────────── 启动命令（加大） ──────────
        CmdPanel = new Panel { Dock = DockStyle.Top, Size = new Size(1020, 236), BackColor = FormBg };
        CmdTitleLbl = new Label { Text = "启动命令", AutoSize = true, Location = new Point(18, 10), ForeColor = DimC };
        CopyBtn = MakeGhostButton("复制", 70);
        CopyBtn.Location = new Point(1020 - 16 - 70, 5);
        CopyBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        OpenParamBtn = MakeGhostButton("打开参数文件", 110);
        OpenParamBtn.Location = new Point(1020 - 16 - 70 - 8 - 110, 5);   // 放在「复制」左侧
        OpenParamBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        EnvBtn = MakeGhostButton("环境变量", 96);
        EnvBtn.Location = new Point(1020 - 16 - 70 - 8 - 110 - 8 - 96, 5);   // 放在「打开参数文件」左侧
        EnvBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        ParamBox = new RichTextBox {
            // 满宽：与 LogBox 同一条左右基准（原先 14px 内缩，导致参数井/日志井两套井边距，
            // 且两条竖滚动条右缘差 13.6px 不在同一条竖线上）。标题与按钮仍是 18/16px 内缩。
            Location = new Point(0, 36),
            Size = new Size(1020, 168),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            BackColor = Well, ForeColor = Color.FromArgb(201, 209, 220),
            BorderStyle = BorderStyle.None,
            ReadOnly = true, WordWrap = true, DetectUrls = false,
            Font = new Font("Consolas", 9.5F)
        };
        NoteLbl = new Label { Text = "参数来自模型同名 .txt 文件（只读），行首 # 为注释", AutoSize = true, Location = new Point(18, 212), ForeColor = DimC };

        // ────────── 日志 ──────────
        LogPanel = new Panel { Dock = DockStyle.Fill, BackColor = FormBg };
        LogHead = new Panel { Dock = DockStyle.Top, Size = new Size(1020, 34), BackColor = Surface };
        LogTitleLbl = new Label { Text = "运行日志", AutoSize = true, Location = new Point(18, 10), ForeColor = DimC };
        ClearLogBtn = MakeGhostButton("清空", 70);
        ClearLogBtn.Location = new Point(1020 - 16 - 70, 4);
        ClearLogBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        LogBox = new RichTextBox {
            Dock = DockStyle.Fill,
            BackColor = Well, ForeColor = Color.FromArgb(154, 164, 178),
            BorderStyle = BorderStyle.None,
            ReadOnly = true, WordWrap = false, DetectUrls = false,
            Font = new Font("Consolas", 9.5F)
        };

        // ────────── 底栏 ──────────
        BottomPanel = new Panel { Dock = DockStyle.Bottom, Size = new Size(1020, 56), BackColor = FormBg };
        StatusDot = new Label { Text = "●", AutoSize = true, Location = new Point(18, 20), ForeColor = DimC, Font = new Font("Microsoft YaHei UI", 9F) };
        StatusLbl = new Label { Text = "已停止", AutoSize = true, Location = new Point(40, 20), ForeColor = DimC, Anchor = AnchorStyles.Left | AnchorStyles.Right };
        StartBtn = new Button {
            Text = "启动服务", Size = new Size(110, 30), Location = new Point(1020 - 16 - 110, 13),
            Anchor = AnchorStyles.Right,
            FlatStyle = FlatStyle.Flat, BackColor = StartBg, ForeColor = Color.FromArgb(245, 247, 250),
            Font = new Font("Microsoft YaHei UI", 9.5F)
        };
        StartBtn.FlatAppearance.BorderColor = StartBd;
        StartBtn.FlatAppearance.BorderSize = 1;
        StopBtn = new Button {
            Text = "停止", Size = new Size(76, 30), Location = new Point(1020 - 16 - 110 - 8 - 76, 13),
            Anchor = AnchorStyles.Right,
            FlatStyle = FlatStyle.Flat, BackColor = Surface, ForeColor = RedC,
            Font = new Font("Microsoft YaHei UI", 9.5F)
        };
        StopBtn.FlatAppearance.BorderColor = StopBd;
        StopBtn.FlatAppearance.BorderSize = 1;

        // ────────── 组装 ──────────
        TopPanel.Controls.Add(BrandDot);
        TopPanel.Controls.Add(BrandLbl);
        TopPanel.Controls.Add(RefreshBtn);

        SelectPanel.Controls.Add(EngineLbl);
        SelectPanel.Controls.Add(EngineCb);
        SelectPanel.Controls.Add(ModelLbl);
        SelectPanel.Controls.Add(ModelCb);

        CmdPanel.Controls.Add(CmdTitleLbl);
        CmdPanel.Controls.Add(CopyBtn);
        CmdPanel.Controls.Add(OpenParamBtn);
        CmdPanel.Controls.Add(EnvBtn);
        CmdPanel.Controls.Add(ParamBox);
        CmdPanel.Controls.Add(NoteLbl);

        LogHead.Controls.Add(LogTitleLbl);
        LogHead.Controls.Add(ClearLogBtn);
        LogPanel.Controls.Add(LogBox);      // Fill 先加
        LogPanel.Controls.Add(LogHead);     // Top 后加

        BottomPanel.Controls.Add(StatusDot);
        BottomPanel.Controls.Add(StatusLbl);
        BottomPanel.Controls.Add(StartBtn);
        BottomPanel.Controls.Add(StopBtn);

        // Dock 解析按逆 z 序：Fill 先加，Bottom 次之，Top 自上而下依次后加
        this.Controls.Add(LogPanel);
        this.Controls.Add(BottomPanel);
        this.Controls.Add(CmdPanel);
        this.Controls.Add(SelectPanel);
        this.Controls.Add(TopPanel);

        // ────────── Form ──────────
        this.Font = new Font("Microsoft YaHei UI", 9F);
        this.AutoScaleMode = AutoScaleMode.Dpi;
        this.AutoScaleDimensions = new SizeF(96F, 96F);
        this.ClientSize = new Size(1020, 640);
        // 顶栏 52 + 下拉 64 + 命令 236 + 底栏 56 = 408 固定高度，再小日志区会被挤没、按钮被裁掉
        this.MinimumSize = new Size(820, 600);
        this.BackColor = FormBg;
        this.ForeColor = TextC;
        this.StartPosition = FormStartPosition.CenterScreen;
        this.Text = "本地大模型启动器";

        this.ResumeLayout(false);
    }

    private static ComboBox MakeDarkCombo() => new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        BackColor = Surface, ForeColor = TextC,
        Font = new Font("Microsoft YaHei UI", 9F)
    };

    private static Button MakeGhostButton(string text, int width) => new()
    {
        Text = text, Width = width, Height = 28,
        FlatStyle = FlatStyle.Flat, BackColor = Surface, ForeColor = TextC,
        Font = new Font("Microsoft YaHei UI", 9F)
    };
}
