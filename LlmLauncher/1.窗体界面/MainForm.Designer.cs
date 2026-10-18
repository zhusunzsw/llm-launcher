using System;
using System.Drawing;
using System.Windows.Forms;

namespace LlmLauncher;

partial class MainForm
{
    // 控件（命名与旧版保持兼容：RefreshBtn / EngineCb / ParamBox / StartBtn / StopBtn / LogBox / StatusLbl）
    private Button        RefreshBtn;
    private ComboBox      EngineCb;
    /// <summary>模型卡片条（替换原模型下拉）：格式 / 大小 / 档数在点选之前就看得见。
    /// 类型是 MainForm.cs 里的嵌套类 —— 嵌套才能直接复用本文件的调色板与字体常量。</summary>
    private ModelCardStrip ModelCards;
    private RichTextBox   ParamBox;
    private Button        StartBtn;
    private Button        StopBtn;
    private Button        BenchBtn;
    private Button        MonitorBtn;
    private Button        WebBtn;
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
    /// <summary>日志等级过滤（全部 / 警告+错误 / 仅错误）。过滤只是「显示哪几行」，
    /// 缓冲里始终留最近 2000 行原文 —— 切回「全部」时被藏起来的行原样回来。</summary>
    private ComboBox      LogFilterCb;
    /// <summary>从当前位置往下跳下一条错误行（到底回绕），红框标出。</summary>
    private Button        ErrNavBtn;
    private Label         SelTitleLbl;
    private Label         EngineLbl;
    private Label         CmdTitleLbl;
    /// <summary>运行指标条（日志标题下方一条）：解码 / prefill / draft 命中。
    /// 只放引擎自己在日志里报的三个数，不需要额外采样线程；显存余量要开 LHM（实测 250ms 左右），
    /// 每秒在主线程跑一次会卡界面，那项仍归「性能监控」窗。</summary>
    private Panel         MetricsBar;
    private Label         MTpsK;
    private Label         MTpsV;
    private Label         MPfK;
    private Label         MPfV;
    private Label         MDraftK;
    private Label         MDraftV;
    /// <summary>参数档选择：模型同名 .txt 是「默认档」，旁边 `模型.xxxx.txt` 是各预设档。
    /// 无预设档时两者都隐藏（不占位、不留空下拉）。</summary>
    private ComboBox      PresetCb;
    private Label         PresetLbl;
    /// <summary>最近使用的「引擎+模型+档」组合（ui-state.json，最多 5 条），点开是菜单。</summary>
    private Button        RecentBtn;
    private Label         LogTitleLbl;
    private Label         StatusDot;
    /// <summary>日志空态占位文案。**必须是叠在 LogBox 之上的独立 Label** —— RichTextBox 是原生控件，
    /// 它的 Paint 事件里画的东西会被原生重绘立刻擦掉（实测：画了看不见），只能用一个 Label 盖在上面。</summary>
    private Label         LogHintLbl;

    protected override void Dispose(bool disposing)
    {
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

    // ── 层级补充色（2026-10-10 UI 改版）──
    // BodyC：正文级文字（表格/日志/参数元信息/状态行）。DimC 只留给字段标签与单位，
    //        否则「标签」和「内容」同色，整屏没有扫描路径（原实现两处都用 DimC）。
    // Raise / RaiseHi：幽灵按钮底。原先幽灵按钮 = Surface（#171b22）压在 FormBg（#101318）上只有 1.08，
    //        按钮边界几乎不可见；提到 #1f242e 后是 1.20，配合 hover 才有「这是个能点的东西」。
    // BorderStrong：容器轮廓（分隔条、表格网格线）。BorderC 对 FormBg 仅 1.40，等于没画。
    private static readonly Color BodyC    = Color.FromArgb(163, 173, 187); // #a3adbb
    private static readonly Color Raise    = Color.FromArgb(31, 36, 46);    // #1f242e
    private static readonly Color RaiseHi  = Color.FromArgb(38, 45, 56);    // #262d38
    private static readonly Color RaiseLo  = Color.FromArgb(23, 27, 34);    // #171b22
    private static readonly Color BorderStrong = Color.FromArgb(58, 68, 83); // #3a4453

    // 字体静态复用（同 BenchForm.Designer）：原先 12 处内联 new Font(...)，每次开窗都新建 12 个
    // GDI 字体对象，其中 6 处同值。Font 从不被 mutate（只整体赋值），静态共享安全。
    private static readonly Font UiFont      = new("Microsoft YaHei UI", 9F);
    private static readonly Font UiBoldFont  = new("Microsoft YaHei UI", 10F, FontStyle.Bold);
    private static readonly Font MidBoldFont = new("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
    private static readonly Font MidFont     = new("Microsoft YaHei UI", 9.5F);
    private static readonly Font MonoFont    = new("Consolas", 10F);
    private static readonly Font MonoSmFont  = new("Consolas", 9.5F);

    /// <summary>布局：① 引擎下拉 + 模型卡片条 + 重新扫描 ② 启动命令（可滚动）③ 日志（标题行 + 指标条 + 正文）④ 底栏（状态 + 停止/启动服务）。
    /// 原顶栏（品牌名 + 重新扫描）已去掉：品牌名与窗口标题栏重复，省下的 52px 全归日志区。
    /// 左右边距统一 16px（原先左 18/右 16 不对称）。
    /// 文字类控件（Label）的 Y：与同一行里「有边框控件内的文字」按笔画光学中心对齐来定，不是按控件框居中——
    /// 按钮/下拉的文字在框内本身就偏下 2~3px（125% DPI 实测），所以标签 Y 要比「(行高-标签高)/2」再大 2px。</summary>
    private void InitializeComponent()
    {
        this.SuspendLayout();

        // ────────── 引擎 / 模型下拉行 + 重新扫描 ──────────
        SelectPanel = new Panel { Dock = DockStyle.Top, Size = new Size(1020, 130), BackColor = FormBg };
        SelTitleLbl = new Label { Text = "1 选择引擎与模型", AutoSize = true, Location = new Point(16, 10), ForeColor = TextC, Font = UiBoldFont };
        EngineLbl = new Label { Text = "引擎", AutoSize = true, Location = new Point(176, 15), ForeColor = DimC };
        EngineCb = MakeDarkCombo();
        EngineCb.Location = new Point(216, 10);
        EngineCb.Width = 200;
        RefreshBtn = MakeGhostButton("重新扫描", 96);
        RefreshBtn.Location = new Point(1020 - 16 - 96, 10);
        RefreshBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;   // 随窗口宽度贴右，避免缩窗后被挤出可视区
        // 满宽（与参数井/日志井同一条左右基准），左右内边距由卡片条自己按 16px 画。
        ModelCards = new ModelCardStrip { Location = new Point(0, 40), Size = new Size(1020, 84),
                                          Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };

        // ────────── 启动命令 ──────────
        CmdPanel = new Panel { Dock = DockStyle.Top, Size = new Size(1020, 212), BackColor = FormBg };
        CmdTitleLbl = new Label { Text = "2 确认启动命令", AutoSize = true, Location = new Point(16, 10), ForeColor = TextC, Font = UiBoldFont };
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
        // 参数档：右侧四个按钮占掉 616 起的位置，标题「启动命令」到 88 为止，中间这块原本空着。
        // 放在这里而不是选择行：它属于「参数」这一块，且能与下面的参数文件路径上下呼应。
        PresetLbl = new Label { Text = "参数档", AutoSize = true, Location = new Point(88, 10), ForeColor = DimC, Visible = false };
        PresetCb = MakeDarkCombo();
        PresetCb.Location = new Point(132, 5);
        PresetCb.Width = 250;
        PresetCb.Visible = false;
        // 最近使用：紧挨参数档下拉（382 结束），到右侧那排按钮（608 起）之间还有富余。
        // 左锚而不是右锚——这块空间在标题词与右锚按钮组之间，缩窗时先被挤的是它，不是按钮组。
        RecentBtn = MakeGhostButton("最近", 70);
        RecentBtn.Location = new Point(392, 5);
        ParamBox = new RichTextBox {
            // 满宽：与 LogBox 同一条左右基准（原先 14px 内缩，导致参数井/日志井两套井边距，
            // 且两条竖滚动条右缘差 13.6px 不在同一条竖线上）。标题与按钮仍是 18/16px 内缩。
            Location = new Point(0, 36),
            Size = new Size(1020, 168),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            BackColor = Well, ForeColor = Color.FromArgb(201, 209, 220),
            BorderStyle = BorderStyle.None,
            ReadOnly = true, WordWrap = true, DetectUrls = false,
            Font = MonoFont
        };
        // 参数卡下方的「参数来自模型同名 .txt 文件（只读），行首 # 为注释」提示已去掉：
        // 参数来源在参数卡内已有「参数文件: <路径>」一行，重复说明占一行高度、只会挤掉日志区。

        // ────────── 日志 ──────────
        LogPanel = new Panel { Dock = DockStyle.Fill, BackColor = FormBg };
        // 与「启动命令」同为扁平标题（原先一条 Surface 凸起底板，两个区块标题处理不一致）
        LogHead = new Panel { Dock = DockStyle.Top, Size = new Size(1020, 34), BackColor = FormBg };
        LogTitleLbl = new Label { Text = "3 运行日志", AutoSize = true, Location = new Point(16, 10), ForeColor = TextC, Font = UiBoldFont };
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
            Font = UiFont
        };
        // 等级过滤 + 跳错误行：查找框右侧原本空着（到右锚那排按钮还有 450px）。
        LogFilterCb = MakeDarkCombo();
        LogFilterCb.Location = new Point(304, 4);
        LogFilterCb.Width = 104;
        LogFilterCb.Items.AddRange(new object[] { "全部等级", "警告+错误", "仅错误" });
        LogFilterCb.SelectedIndex = 0;
        ErrNavBtn = MakeGhostButton("下一条错误", 100);
        ErrNavBtn.Location = new Point(416, 4);
        // 指标条：日志标题行正下方的一条。放在这里而不是底栏 —— 它和日志是同一件事
        // （看引擎当下跑成什么样），底栏是「服务状态 + 按钮」，两者混在一行会被按钮抢掉宽度。
        MetricsBar = new Panel { Dock = DockStyle.Top, Size = new Size(1020, 34), BackColor = FormBg };
        MTpsK = new Label { Text = "解码", AutoSize = true, Location = new Point(16, 4), ForeColor = DimC };
        MTpsV = new Label { Text = "—", AutoSize = true, Location = new Point(16, 17), ForeColor = DimC, Font = MidBoldFont };
        MPfK = new Label { Text = "prefill", AutoSize = true, Location = new Point(176, 4), ForeColor = DimC };
        MPfV = new Label { Text = "—", AutoSize = true, Location = new Point(176, 17), ForeColor = DimC, Font = MidBoldFont };
        MDraftK = new Label { Text = "draft 命中", AutoSize = true, Location = new Point(336, 4), ForeColor = DimC };
        MDraftV = new Label { Text = "—", AutoSize = true, Location = new Point(336, 17), ForeColor = DimC, Font = MidBoldFont };
        MetricsBar.Controls.Add(MTpsK);
        MetricsBar.Controls.Add(MTpsV);
        MetricsBar.Controls.Add(MPfK);
        MetricsBar.Controls.Add(MPfV);
        MetricsBar.Controls.Add(MDraftK);
        MetricsBar.Controls.Add(MDraftV);
        LogBox = new RichTextBox {
            Dock = DockStyle.Fill,
            BackColor = Well, ForeColor = BodyC,
            BorderStyle = BorderStyle.None,
            ReadOnly = true, WordWrap = false, DetectUrls = false,
            // 查找命中时焦点还在查找框里，HideSelection 默认 true 会把高亮藏掉
            HideSelection = false,
            Font = MonoSmFont
        };

        // ────────── 底栏 ──────────
        BottomPanel = new Panel { Dock = DockStyle.Bottom, Size = new Size(1020, 56), BackColor = FormBg };
        StatusDot = new Label { Text = "●", AutoSize = true, Location = new Point(16, 20), ForeColor = DimC, Font = UiFont };
        // AutoSize 关掉才能截断：AutoSize 的 Label 会顶宽到文字全长，把右侧按钮顶出可视区（原实现无上限）。
        // 宽度 = 最左按钮(WebBtn x=550) - 16 间隙 - 左起点 38；AutoEllipsis 只画省略号，全文交给 ToolTip。
        StatusLbl = new Label {
            Text = "已停止", AutoSize = false, AutoEllipsis = true,
            Location = new Point(38, 20), Size = new Size(1020 - 16 - 110 - 8 - 76 - 8 - 70 - 8 - 70 - 8 - 96 - 16 - 38, 18),
            ForeColor = BodyC, Anchor = AnchorStyles.Left | AnchorStyles.Right,
        };
        StatusTip = new ToolTip();
        StatusLbl.Click += (_, _) => ShowConfigWarnings();   // 只在有警告时是手型（见 SetStatus）
        // 主操作 32 高、幽灵按钮 28：拉开 4px 才是能被看见的主次分层（原 30 vs 28 的 2px 只是显得不齐）
        // 文字用纯白而非 #f5f7fa：#f5f7fa 压在 StartBg 上对比度 3.33（不达 AA 4.5），
        // 全屏唯一的 CTA 反而比旁边幽灵按钮更难读 —— 纯白是 4.63。
        StartBtn = new ThemedButton {
            Text = "启动服务", Size = new Size(110, 32), Location = new Point(1020 - 16 - 110, 12),
            Anchor = AnchorStyles.Right,
            FlatStyle = FlatStyle.Flat, BackColor = StartBg, ForeColor = Color.White,
            Font = MidBoldFont, Rim = StartBd
        };
        StopBtn = new ThemedButton {
            Text = "停止", Size = new Size(76, 32), Location = new Point(1020 - 16 - 110 - 8 - 76, 12),
            Anchor = AnchorStyles.Right,
            FlatStyle = FlatStyle.Flat, BackColor = Surface, ForeColor = RedC,
            Font = MidFont, Rim = StopBd
        };
        BenchBtn = MakeGhostButton("测速", 70);
        BenchBtn.Location = new Point(1020 - 16 - 110 - 8 - 76 - 8 - 70 - 8 - 70, 14);   // 「监控」左侧
        BenchBtn.Anchor = AnchorStyles.Right;
        MonitorBtn = MakeGhostButton("监控", 70);
        MonitorBtn.Location = new Point(1020 - 16 - 110 - 8 - 76 - 8 - 70, 14);          // 「停止」左侧
        MonitorBtn.Anchor = AnchorStyles.Right;
        // 「网页对话」在最左：它对应的是**已跑起来的服务**，与「测速」同属运行期功能，
        // 排在启动/停止之后、离状态行最近的一档，不与启动前的选择动作混在一起。
        WebBtn = MakeGhostButton("网页对话", 96);
        WebBtn.Location = new Point(1020 - 16 - 110 - 8 - 76 - 8 - 70 - 8 - 70 - 8 - 96, 14);   // 「测速」左侧
        WebBtn.Anchor = AnchorStyles.Right;

        // ────────── 组装 ──────────
        SelectPanel.Controls.Add(SelTitleLbl);
        SelectPanel.Controls.Add(EngineLbl);
        SelectPanel.Controls.Add(EngineCb);
        SelectPanel.Controls.Add(ModelCards);
        SelectPanel.Controls.Add(RefreshBtn);

        CmdPanel.Controls.Add(CmdTitleLbl);
        CmdPanel.Controls.Add(PresetLbl);
        CmdPanel.Controls.Add(PresetCb);
        CmdPanel.Controls.Add(RecentBtn);
        CmdPanel.Controls.Add(CopyBtn);
        CmdPanel.Controls.Add(OpenParamBtn);
        CmdPanel.Controls.Add(EnvBtn);
        CmdPanel.Controls.Add(ConfigBtn);
        CmdPanel.Controls.Add(ParamBox);

        LogHead.Controls.Add(LogTitleLbl);
        LogHead.Controls.Add(LogFindBox);
        LogHead.Controls.Add(LogFilterCb);
        LogHead.Controls.Add(ErrNavBtn);
        LogHead.Controls.Add(LogDirBtn);
        LogHead.Controls.Add(ExportBtn);
        LogHead.Controls.Add(ClearLogBtn);
        LogPanel.Controls.Add(LogBox);      // Fill 先加
        LogPanel.Controls.Add(MetricsBar);  // 再指标条
        LogPanel.Controls.Add(LogHead);     // Top 最后加 → 最靠上：标题行压在指标条之上
        // 空态提示：叠在 LogBox 之上的浮动 Label（Fill 先加 → 它在最上层，不会被盖）。
        // 不用 LogBox.Paint：RichTextBox 是原生控件，Paint 里画的会被原生重绘立刻擦掉。
        LogHintLbl = new Label
        {
            // 空态统一（UI 评审 S4）：「为什么空 —— 怎么办」，与卡片条 / 参数井同一句读法。
            Text = "还没启动引擎 —— 点「启动服务」后日志会实时显示在这里",
            // BackColor 用 Well 而不是 Transparent：Transparent 的 Label 透出的是**父面板**的 FormBg，
            // 而它压在 Well 色的日志井上，会露出一块颜色不同的方块。
            AutoSize = true, ForeColor = DimC, BackColor = Well,
            Location = new Point(10, 76), Font = UiFont   // 日志正文起点 = 标题行 34 + 指标条 34 + 8
        };
        LogPanel.Controls.Add(LogHintLbl);
        LogHintLbl.BringToFront();   // LogBox 是 Fill，按 z 序规则会盖住后加的浮动 Label，必须显式提到最前
        // 同为自动编号的受害者：LogBox 先加所以排在前，但 LogHead（含查找框）在视觉上位于其上方。
        LogHead.TabIndex = 0;
        LogBox.TabIndex  = 1;

        BottomPanel.Controls.Add(StatusDot);
        BottomPanel.Controls.Add(StatusLbl);
        BottomPanel.Controls.Add(StartBtn);
        BottomPanel.Controls.Add(StopBtn);
        BottomPanel.Controls.Add(BenchBtn);
        BottomPanel.Controls.Add(MonitorBtn);
        BottomPanel.Controls.Add(WebBtn);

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
        this.Font = UiFont;
        this.AutoScaleMode = AutoScaleMode.Dpi;
        this.AutoScaleDimensions = new SizeF(96F, 96F);
        this.ClientSize = new Size(1020, 720);
        // 选择区 130（标题行 + 卡片条）+ 命令 212 + 底栏 56 = 398 固定高度，再小日志区会被挤没、按钮被裁掉
        this.MinimumSize = new Size(820, 600);
        this.BackColor = FormBg;
        this.ForeColor = TextC;
        this.StartPosition = FormStartPosition.CenterScreen;
        this.Text = "本地大模型启动器";
        // 标题栏/任务栏图标（exe 文件图标由 csproj 的 ApplicationIcon 决定，两者同源 Assets/Icons/app.ico）
        this.Icon = IconService.App;
        // 让 Ctrl+F / F3 在**任意焦点位置**都生效（否则焦点在日志正文里时快捷键失灵）
        this.KeyPreview = true;

        this.ResumeLayout(false);
    }

    /// <summary>深色下拉框。为什么必须自绘（UI 评审 S1）：SetColorMode(Dark) 会接管原生 ComboBox 的绘制，
    /// 这里设的 BackColor=Surface 被静默忽略，实测底色是系统的 #333333 —— 全屏唯一一块不是这套皮肤的方块。
    /// OwnerDrawFixed 之后条目矩形由我们填色（框内与展开列表同一套），系统只剩右侧那 17px 箭头是原生的。</summary>
    private static ComboBox MakeDarkCombo()
    {
        var cb = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            BackColor = Surface, ForeColor = TextC,
            DrawMode = DrawMode.OwnerDrawFixed,
            Font = UiFont
        };
        cb.DrawItem += (_, e) => PaintComboItem(cb, e);
        return cb;
    }

    /// <summary>下拉条目自绘。框内（收起）与展开列表要分开判：收起时选中项同样带 Selected 位，
    /// 只认 Selected 会让收起的下拉永远停在 hover 色上。ComboBoxEdit 位正是「这一笔画在框里」。</summary>
    private static void PaintComboItem(ComboBox cb, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;                       // 空列表：让系统画，别填一块自己的色
        var inList = (e.State & DrawItemState.ComboBoxEdit) == 0;
        var hot    = inList && (e.State & DrawItemState.Selected) != 0;
        using (var bg = new SolidBrush(hot ? RaiseHi : Surface))
            e.Graphics.FillRectangle(bg, e.Bounds);
        TextRenderer.DrawText(e.Graphics, cb.Items[e.Index]?.ToString() ?? string.Empty, cb.Font,
            new Rectangle(e.Bounds.X + 4, e.Bounds.Y, Math.Max(0, e.Bounds.Width - 4), e.Bounds.Height),
            cb.Enabled ? TextC : DimC,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }

    /// <summary>幽灵按钮：底色提到 Raise（#1f242e）才看得见边界，并挂上手写的 hover / 按下反馈。
    /// 为什么手写而不用 FlatAppearance.MouseOverBackColor：SetColorMode(Dark) 会接管 Flat 按钮的系统绘制，
    /// 悬停高亮一并丢失（同一原因使 BorderColor 被忽略，见 Program.cs）。只改 BackColor，不动 ForeColor ——
    /// 「停止 / 测速」的 ForeColor 由 SetRunning() 按运行状态改，不能被悬停覆盖。</summary>
    private static Button MakeGhostButton(string text, int width)
    {
        var b = new ThemedButton
        {
            Text = text, Width = width, Height = 28,
            FlatStyle = FlatStyle.Flat, BackColor = Raise, ForeColor = TextC,
            Font = UiFont, Rim = BorderStrong
        };
        b.MouseEnter += (_, _) => b.BackColor = RaiseHi;
        b.MouseLeave += (_, _) => b.BackColor = Raise;
        b.MouseDown  += (_, _) => b.BackColor = RaiseLo;
        b.MouseUp    += (_, _) => b.BackColor = RaiseHi;   // 光标已移出时 MouseLeave 会紧接着改回 Raise
        return b;
    }
}
