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
    private Button        BenchBtn;
    private Button        MonitorBtn;
    private RichTextBox   LogBox;
    private Label         StatusLbl;
    private ToolTip       StatusTip;

    // 新版布局新增
    private Panel         SelectPanel;
    private Panel         CmdPanel;
    private Panel         LogPanel;
    private Panel         LogHead;
    private Panel         BottomPanel;
    private Button        CopyBtn;
    private Button        OpenParamBtn;
    private Button        EnvBtn;
    private Button        ConfigBtn;
    private Button        ClearLogBtn;
    private Button        ExportBtn;
    private Button        LogDirBtn;
    private TextBox       LogFindBox;
    private Label         EngineLbl;
    private Label         ModelLbl;
    private Label         CmdTitleLbl;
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

    /// <summary>布局：① 引擎/模型下拉 + 重新扫描 ② 启动命令（可滚动）③ 日志 ④ 底栏（状态 + 停止/启动服务）。
    /// 原顶栏（品牌名 + 重新扫描）已去掉：品牌名与窗口标题栏重复，省下的 52px 全归日志区。
    /// 左右边距统一 16px（原先左 18/右 16 不对称）。
    /// 文字类控件（Label）的 Y：与同一行里「有边框控件内的文字」按笔画光学中心对齐来定，不是按控件框居中——
    /// 按钮/下拉的文字在框内本身就偏下 2~3px（125% DPI 实测），所以标签 Y 要比「(行高-标签高)/2」再大 2px。</summary>
    private void InitializeComponent()
    {
        this.SuspendLayout();

        // ────────── 引擎 / 模型下拉行 + 重新扫描 ──────────
        SelectPanel = new Panel { Dock = DockStyle.Top, Size = new Size(1020, 48), BackColor = FormBg };
        EngineLbl = new Label { Text = "引擎", AutoSize = true, Location = new Point(16, 15), ForeColor = DimC };
        EngineCb = MakeDarkCombo();
        EngineCb.Location = new Point(56, 10);
        EngineCb.Width = 190;
        ModelLbl = new Label { Text = "模型", AutoSize = true, Location = new Point(262, 15), ForeColor = DimC };
        ModelCb = MakeDarkCombo();
        ModelCb.Location = new Point(302, 10);
        ModelCb.Width = 1020 - 302 - 96 - 8 - 16;   // 右侧给「重新扫描」留位
        ModelCb.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        RefreshBtn = MakeGhostButton("重新扫描", 96);
        RefreshBtn.Location = new Point(1020 - 16 - 96, 10);
        RefreshBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;   // 随窗口宽度贴右，避免缩窗后被挤出可视区

        // ────────── 启动命令 ──────────
        CmdPanel = new Panel { Dock = DockStyle.Top, Size = new Size(1020, 212), BackColor = FormBg };
        CmdTitleLbl = new Label { Text = "启动命令", AutoSize = true, Location = new Point(16, 10), ForeColor = DimC, Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold) };
        CopyBtn = MakeGhostButton("复制", 70);
        CopyBtn.Location = new Point(1020 - 16 - 70, 5);
        CopyBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        OpenParamBtn = MakeGhostButton("打开参数文件", 110);
        OpenParamBtn.Location = new Point(1020 - 16 - 70 - 8 - 110, 5);   // 放在「复制」左侧
        OpenParamBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        EnvBtn = MakeGhostButton("环境变量", 96);
        EnvBtn.Location = new Point(1020 - 16 - 70 - 8 - 110 - 8 - 96, 5);   // 放在「打开参数文件」左侧
        EnvBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        // 「打开配置」= 定位 config.json / ui-state.json 所在目录。缺配置、exe 找不到、要加引擎时，
        // 警告只告诉你路径、却要自己一层层点进资源管理器 —— 这条给它一个常驻出口。
        ConfigBtn = MakeGhostButton("打开配置", 96);
        ConfigBtn.Location = new Point(1020 - 16 - 70 - 8 - 110 - 8 - 96 - 8 - 96, 5);
        ConfigBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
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
        // 参数卡下方的「参数来自模型同名 .txt 文件（只读），行首 # 为注释」提示已去掉：
        // 参数来源在参数卡内已有「参数文件: <路径>」一行，重复说明占一行高度、只会挤掉日志区。

        // ────────── 日志 ──────────
        LogPanel = new Panel { Dock = DockStyle.Fill, BackColor = FormBg };
        // 与「启动命令」同为扁平标题（原先一条 Surface 凸起底板，两个区块标题处理不一致）
        LogHead = new Panel { Dock = DockStyle.Top, Size = new Size(1020, 34), BackColor = FormBg };
        LogTitleLbl = new Label { Text = "运行日志", AutoSize = true, Location = new Point(16, 10), ForeColor = DimC, Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold) };
        ClearLogBtn = MakeGhostButton("清空", 70);
        ClearLogBtn.Location = new Point(1020 - 16 - 70, 4);
        ClearLogBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        // 「导出」把**当前可见的 UI 缓冲**存成文件；「日志目录」打开 logs/（LogFile 轮转保留 10 个
        // engine-*.log，此前 UI 里没有任何入口能走到它们）。两者职责不同：前者是你眼前这份（含
        // [cmd]/[日志] 这类界面行），后者是历次启动的完整落盘副本。
        ExportBtn = MakeGhostButton("导出", 70);
        ExportBtn.Location = new Point(1020 - 16 - 70 - 8 - 70, 4);
        ExportBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        LogDirBtn = MakeGhostButton("日志目录", 96);
        LogDirBtn.Location = new Point(1020 - 16 - 70 - 8 - 70 - 8 - 96, 4);
        LogDirBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        // 查找框：2000 行的日志里靠肉眼找 error 不现实。用 RichTextBox 原生 Find（见 MainForm.FindNext）。
        LogFindBox = new TextBox {
            Location = new Point(96, 6), Width = 200,
            BackColor = Well, ForeColor = TextC, BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Microsoft YaHei UI", 9F)
        };
        LogBox = new RichTextBox {
            Dock = DockStyle.Fill,
            BackColor = Well, ForeColor = Color.FromArgb(154, 164, 178),
            BorderStyle = BorderStyle.None,
            ReadOnly = true, WordWrap = false, DetectUrls = false,
            // 查找命中时焦点还在查找框里，HideSelection 默认 true 会把高亮藏掉
            HideSelection = false,
            Font = new Font("Consolas", 9.5F)
        };

        // ────────── 底栏 ──────────
        BottomPanel = new Panel { Dock = DockStyle.Bottom, Size = new Size(1020, 56), BackColor = FormBg };
        StatusDot = new Label { Text = "●", AutoSize = true, Location = new Point(16, 20), ForeColor = DimC, Font = new Font("Microsoft YaHei UI", 9F) };
        // AutoSize 关掉才能截断：AutoSize 的 Label 会顶宽到文字全长，把右侧按钮顶出可视区（原实现无上限）。
        // 宽度 = 最左按钮(BenchBtn x=654) - 16 间隙 - 左起点 38；AutoEllipsis 只画省略号，全文交给 ToolTip。
        StatusLbl = new Label {
            Text = "已停止", AutoSize = false, AutoEllipsis = true,
            Location = new Point(38, 20), Size = new Size(1020 - 16 - 110 - 8 - 76 - 8 - 70 - 8 - 70 - 16 - 38, 18),
            ForeColor = DimC, Anchor = AnchorStyles.Left | AnchorStyles.Right,
        };
        StatusTip = new ToolTip();
        // 主操作 32 高、幽灵按钮 28：拉开 4px 才是能被看见的主次分层（原 30 vs 28 的 2px 只是显得不齐）
        StartBtn = new Button {
            Text = "启动服务", Size = new Size(110, 32), Location = new Point(1020 - 16 - 110, 12),
            Anchor = AnchorStyles.Right,
            FlatStyle = FlatStyle.Flat, BackColor = StartBg, ForeColor = Color.FromArgb(245, 247, 250),
            Font = new Font("Microsoft YaHei UI", 9.5F)
        };
        StartBtn.FlatAppearance.BorderColor = StartBd;
        StartBtn.FlatAppearance.BorderSize = 1;
        StopBtn = new Button {
            Text = "停止", Size = new Size(76, 32), Location = new Point(1020 - 16 - 110 - 8 - 76, 12),
            Anchor = AnchorStyles.Right,
            FlatStyle = FlatStyle.Flat, BackColor = Surface, ForeColor = RedC,
            Font = new Font("Microsoft YaHei UI", 9.5F)
        };
        StopBtn.FlatAppearance.BorderColor = StopBd;
        StopBtn.FlatAppearance.BorderSize = 1;
        BenchBtn = MakeGhostButton("测速", 70);
        BenchBtn.Location = new Point(1020 - 16 - 110 - 8 - 76 - 8 - 70 - 8 - 70, 14);   // 「监控」左侧
        BenchBtn.Anchor = AnchorStyles.Right;
        MonitorBtn = MakeGhostButton("监控", 70);
        MonitorBtn.Location = new Point(1020 - 16 - 110 - 8 - 76 - 8 - 70, 14);          // 「停止」左侧
        MonitorBtn.Anchor = AnchorStyles.Right;

        // ────────── 组装 ──────────
        SelectPanel.Controls.Add(EngineLbl);
        SelectPanel.Controls.Add(EngineCb);
        SelectPanel.Controls.Add(ModelLbl);
        SelectPanel.Controls.Add(ModelCb);
        SelectPanel.Controls.Add(RefreshBtn);

        CmdPanel.Controls.Add(CmdTitleLbl);
        CmdPanel.Controls.Add(CopyBtn);
        CmdPanel.Controls.Add(OpenParamBtn);
        CmdPanel.Controls.Add(EnvBtn);
        CmdPanel.Controls.Add(ConfigBtn);
        CmdPanel.Controls.Add(ParamBox);

        LogHead.Controls.Add(LogTitleLbl);
        LogHead.Controls.Add(LogFindBox);
        LogHead.Controls.Add(LogDirBtn);
        LogHead.Controls.Add(ExportBtn);
        LogHead.Controls.Add(ClearLogBtn);
        LogPanel.Controls.Add(LogBox);      // Fill 先加
        LogPanel.Controls.Add(LogHead);     // Top 后加
        // 同为自动编号的受害者：LogBox 先加所以排在前，但 LogHead（含查找框）在视觉上位于其上方。
        LogHead.TabIndex = 0;
        LogBox.TabIndex  = 1;

        BottomPanel.Controls.Add(StatusDot);
        BottomPanel.Controls.Add(StatusLbl);
        BottomPanel.Controls.Add(StartBtn);
        BottomPanel.Controls.Add(StopBtn);
        BottomPanel.Controls.Add(BenchBtn);
        BottomPanel.Controls.Add(MonitorBtn);

        // Dock 解析按逆 z 序：Fill 先加，Bottom 次之，Top 自上而下依次后加
        this.Controls.Add(LogPanel);
        this.Controls.Add(BottomPanel);
        this.Controls.Add(CmdPanel);
        this.Controls.Add(SelectPanel);

        // Tab 顺序显式对齐**视觉自上而下**。Controls.Add 会按加入顺序自动编号，而这里必须逆 z 序加入
        // （见上），于是自动编号恰好是反的：Tab 从日志区起步、往上跳到底部按钮再到命令卡，
        // 最后才轮到最上面的引擎/模型下拉 —— 键盘用户第一次按 Tab 就落在页面中段。
        SelectPanel.TabIndex = 0;
        CmdPanel.TabIndex    = 1;
        LogPanel.TabIndex    = 2;
        BottomPanel.TabIndex = 3;

        // ────────── Form ──────────
        this.Font = new Font("Microsoft YaHei UI", 9F);
        this.AutoScaleMode = AutoScaleMode.Dpi;
        this.AutoScaleDimensions = new SizeF(96F, 96F);
        this.ClientSize = new Size(1020, 640);
        // 下拉行 48 + 命令 212 + 底栏 56 = 316 固定高度，再小日志区会被挤没、按钮被裁掉
        this.MinimumSize = new Size(820, 600);
        this.BackColor = FormBg;
        this.ForeColor = TextC;
        this.StartPosition = FormStartPosition.CenterScreen;
        this.Text = "本地大模型启动器";
        // 让 Ctrl+F / F3 在**任意焦点位置**都生效（否则焦点在日志正文里时快捷键失灵）
        this.KeyPreview = true;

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
