using System.Drawing;
using System.Windows.Forms;

namespace LlmLauncher;

/// <summary>BenchForm 的界面层：配色/字体常量、控件字段、控件工厂与 InitializeComponent。
/// 功能层（测速流程、日志、曲线绘制、事件处理）全在 BenchForm.cs —— 与 MainForm / MainForm.Designer 同构。
/// 布局不写死缩放坐标：选项区 x 由 OnLoad 的 LayoutOptionRows() 按实测宽度流式排（见 BenchForm.cs）。</summary>
partial class BenchForm
{
    private System.ComponentModel.IContainer components = null;

    // 主题色（与 MainForm.Designer 一致）
    private static readonly Color FormBg  = Color.FromArgb(16, 19, 24);
    private static readonly Color Surface = Color.FromArgb(23, 27, 34);
    private static readonly Color Well    = Color.FromArgb(18, 21, 28);
    private static readonly Color BorderC = Color.FromArgb(42, 48, 59);
    private static readonly Color TextC   = Color.FromArgb(214, 219, 227);
    private static readonly Color DimC    = Color.FromArgb(139, 148, 163);
    private static readonly Color GreenC  = Color.FromArgb(63, 185, 80);
    private static readonly Color RedC    = Color.FromArgb(248, 81, 73);
    private static readonly Color StartBg = Color.FromArgb(35, 134, 54);
    private static readonly Color StartBd = Color.FromArgb(46, 160, 67);
    private static readonly Color StopBd  = Color.FromArgb(150, 66, 58);
    private static readonly Color CInfo   = Color.FromArgb(154, 164, 178);
    private static readonly Color CWarn   = Color.FromArgb(210, 153, 34);

    private static readonly Font UiFont    = new("Microsoft YaHei UI", 9F);
    private static readonly Font BoldFont  = new("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
    private static readonly Font MonoFont  = new("Consolas", 9.5F);
    private static readonly Font SmallFont = new("Microsoft YaHei UI", 8F);

    // 控件（功能层只读写这些字段，创建全部在这里）
    private RadioButton   _rbFast;
    private RadioButton   _rbStd;
    private RadioButton   _rbFull;
    private NumericUpDown _rounds;
    private Button        _runBtn;
    private Button        _stopBtn;
    private Button        _histBtn;
    private Label         _statusLbl;
    private Label         _lblLevel;
    private Label         _lblRounds;
    private Label         _lblCorpus;
    private Label         _lblLadder;
    private Label         _lblConc;
    private Label         _lvlHint;
    private Label         _concHint;
    private CheckBox      _ckCount;
    private CheckBox      _ckRand;
    private CheckBox      _ckProse;
    private CheckBox      _ckCustom;
    private CheckBox      _ck128;
    private CheckBox      _ck4k;
    private CheckBox      _ck16k;
    private CheckBox      _ck64k;
    private CheckBox      _ckShort;
    private CheckBox      _ckCc2;
    private CheckBox      _ckCc4;
    private CheckBox      _ckCc8;
    private CheckBox      _ckReuse;
    private CheckBox      _ckPaging;
    private CheckBox      _ckGpu;
    private RichTextBox   _log;
    private DataGridView  _grid;
    private ToolTip       _tip;
    private Panel         _curvePanel;
    private Label         _curveTitle;

    protected override void Dispose(bool disposing)
    {
        if (disposing && (components != null))
            components.Dispose();
        base.Dispose(disposing);
    }

    private void InitializeComponent()
    {
        SuspendLayout();

        // ── 窗体 ──
        StartPosition = FormStartPosition.CenterParent;
        Font = UiFont;
        BackColor = FormBg;
        ForeColor = TextC;
        ClientSize = new Size(1080, 760);
        MinimumSize = new Size(880, 540);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);

        // ── 顶选项区（Top 140）──
        var top = new Panel { Dock = DockStyle.Top, Height = 140, BackColor = FormBg };

        // 第 1~3 行：这里只挂控件，x 全交给 OnLoad 的 LayoutOptionRows() 按实测宽度流式排。
        // 绝不写死坐标——历史 bug：坐标是按 96dpi 手排的，125%/150% 屏上 AutoSize 宽度随字体涨
        // 25%~50%，写死的 x 不涨 → 8px 间距被吃光，勾选框互相盖住（「散文」只剩一条缝）。
        _rbFast = new RadioButton { Text = "快测", AutoSize = true };
        _rbStd  = new RadioButton { Text = "标准测", AutoSize = true };
        _rbFull = new RadioButton { Text = "全面测", AutoSize = true };
        _rbStd.Checked = true;
        _rounds = new NumericUpDown { Minimum = 1, Maximum = 10, Value = 3, Width = 52 };
        StyleNum(_rounds);

        _lblLevel  = new Label { Text = "级别", AutoSize = true, ForeColor = DimC };
        _lblRounds = new Label { Text = "轮数", AutoSize = true, ForeColor = DimC };
        _lblCorpus = new Label { Text = "语料", AutoSize = true, ForeColor = DimC };
        _lblLadder = new Label { Text = "长度阶梯", AutoSize = true, ForeColor = DimC };
        _lblConc   = new Label { Text = "并发", AutoSize = true, ForeColor = DimC };
        _lvlHint = new Label
        {
            AutoSize = true, ForeColor = DimC, Font = SmallFont,
            Text = "快测≈1分钟 · 标准测≈5-10分钟 · 全面测 30 分钟以上（含长预填，别中途关引擎）",
        };
        _concHint = new Label
        {
            AutoSize = true, ForeColor = DimC, Font = SmallFont,
            Text = "仅全面测可用 · 并发受引擎 --max-concurrency 限制时为串行排队",
        };

        _ckCount  = new CheckBox { Text = "数数字", AutoSize = true, Checked = true };
        _ckRand   = new CheckBox { Text = "随机四位数", AutoSize = true, Checked = true };
        _ckProse  = new CheckBox { Text = "散文", AutoSize = true, Checked = true };
        _ckCustom = new CheckBox { Text = "自定义", AutoSize = true };
        _ck128    = new CheckBox { Text = "pp128", AutoSize = true };
        _ck4k     = new CheckBox { Text = "pp4k", AutoSize = true, Checked = true };
        _ck16k    = new CheckBox { Text = "pp16k", AutoSize = true, Checked = true };
        _ck64k    = new CheckBox { Text = "pp64k", AutoSize = true };
        _ckShort  = new CheckBox { Text = "短出128", AutoSize = true, Checked = true };
        _ckCc2    = new CheckBox { Text = "×2路", AutoSize = true, Checked = true };
        _ckCc4    = new CheckBox { Text = "×4路", AutoSize = true, Checked = true };
        _ckCc8    = new CheckBox { Text = "×8路", AutoSize = true };
        _ckReuse  = new CheckBox { Text = "复用测试", AutoSize = true, Checked = true };
        _ckPaging = new CheckBox { Text = "超窗换页", AutoSize = true, Checked = true };
        _ckGpu    = new CheckBox { Text = "GPU采样", AutoSize = true, Checked = true };

        // 第 4 行：按钮 + 状态（面板高 140：三按钮统一 28 高 @ y=106，底边 134 + 6px 余量）
        _runBtn  = MakeBtn("开始", 96, StartBg, TextC, StartBd);
        _stopBtn = MakeBtn("停止", 70, Surface, RedC, StopBd);
        _histBtn = MakeBtn("打开历史CSV", 108, Surface, TextC, BorderC);
        _runBtn.Location  = new Point(16, 106);
        _stopBtn.Location = new Point(120, 106);
        _histBtn.Location = new Point(198, 106);
        _statusLbl = new Label { AutoSize = true, AutoEllipsis = true, ForeColor = DimC, Location = new Point(330, 110) };
        _stopBtn.ForeColor = DimC;   // 未运行时灰

        foreach (var c in new Control[] { _lblLevel, _rbFast, _rbStd, _rbFull, _lblRounds, _rounds, _lvlHint,
                 _lblCorpus, _ckCount, _ckRand, _ckProse, _ckCustom, _lblLadder, _ck128, _ck4k, _ck16k, _ck64k, _ckShort,
                 _lblConc, _ckCc2, _ckCc4, _ckCc8, _ckReuse, _ckPaging, _ckGpu, _concHint,
                 _runBtn, _stopBtn, _histBtn, _statusLbl })
        {
            if (c is RadioButton or CheckBox) { c.ForeColor = TextC; c.BackColor = FormBg; }
            top.Controls.Add(c);
        }

        // 过程日志：标题独立 Top 停靠条（同主窗 LogHead 结构）。
        // 不能用浮动 Label + Fill 内衬：Fill 面板先加入 = z 序最前，会把浮动标题整个盖住。
        // Fill：日志拿中间全部剩余高度（结果表只占「表头 + 6 行」，其余都归日志）。
        var logPanel = new Panel { Dock = DockStyle.Fill, BackColor = FormBg };
        var logHead = new Panel { Dock = DockStyle.Top, Height = 30, BackColor = FormBg };
        var logTitle = new Label { Text = "过程", AutoSize = true, ForeColor = DimC, Font = BoldFont, Location = new Point(16, 7) };
        logHead.Controls.Add(logTitle);
        var logSep = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = BorderC };
        _log = new RichTextBox
        {
            Dock = DockStyle.Fill, ReadOnly = true, WordWrap = false, DetectUrls = false,
            BackColor = Well, ForeColor = CInfo, BorderStyle = BorderStyle.None, Font = MonoFont,
        };
        logPanel.Controls.Add(_log);       // Fill 先加
        logPanel.Controls.Add(logHead);    // Top 后加
        logPanel.Controls.Add(logSep);     // Top 最末 = 最先停靠 = 区顶 1px 分隔线

        // 结果表
        _grid = new DataGridView();
        _tip = new ToolTip();
        BuildGrid();

        // 曲线区：标题同样独立 Top 停靠条
        var curveWrap = new Panel { Dock = DockStyle.Bottom, Height = 188, BackColor = FormBg };
        var curveHead = new Panel { Dock = DockStyle.Top, Height = 24, BackColor = FormBg };
        _curvePanel = new Panel { Dock = DockStyle.Fill, BackColor = Well };
        _curveTitle = new Label { AutoSize = true, ForeColor = DimC, Font = BoldFont };
        _curveTitle.Location = new Point(16, 5);
        _curveTitle.Text = "decode 逐段速度（选中上面的结果行）";
        curveHead.Controls.Add(_curveTitle);
        var curveSep = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = BorderC };
        curveWrap.Controls.Add(_curvePanel);   // Fill 先加
        curveWrap.Controls.Add(curveHead);     // Top 后加
        curveWrap.Controls.Add(curveSep);      // Top 最末 = 区顶 1px 分隔线

        // 结果表：外包一层，区顶同样加 1px 分隔线。高度 = 表头 + 6 行（OnLoad 实测后定，见 LayoutGridArea）
        var gridWrap = new Panel { Dock = DockStyle.Top, Height = 143, BackColor = FormBg };
        var gridSep = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = BorderC };
        gridWrap.Controls.Add(_grid);      // Fill 先加
        gridWrap.Controls.Add(gridSep);    // Top 后加

        // Dock 逆 z 序（最后加入的最先停靠）：top、gridWrap 依次吃顶部，curveWrap 吃底部，
        // logPanel(Fill) 拿中间全部剩余 —— 日志是空间优先方。
        Controls.Add(logPanel);
        Controls.Add(gridWrap);
        Controls.Add(curveWrap);
        Controls.Add(top);

        ResumeLayout(false);
    }

    private void BuildGrid()
    {
        _grid.Dock = DockStyle.Fill;   // 关键：Fill 占中间剩余区（漏了它表格就以默认尺寸浮在左上角，盖住选项区）
        _grid.BackgroundColor = Well;
        _grid.BorderStyle = BorderStyle.None;
        _grid.GridColor = BorderC;
        _grid.EnableHeadersVisualStyles = false;
        _grid.ReadOnly = true;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.RowHeadersVisible = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        _grid.ScrollBars = ScrollBars.Both;   // 行多竖向滚、窗口窄了横向滚（用户要求上下左右都能滚）
        _grid.RowTemplate.Height = 20;        // 26→20：结果行压扁，省下的高度全给过程日志
        _grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Surface, ForeColor = DimC, SelectionBackColor = Surface, SelectionForeColor = DimC,
            Font = SmallFont, Padding = new Padding(4, 2, 4, 2),
        };
        _grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Well, ForeColor = Color.FromArgb(201, 209, 220),
            SelectionBackColor = Surface, SelectionForeColor = TextC, Font = UiFont,
            Padding = new Padding(4, 2, 4, 2),
        };

        void Col(string name, int width, DataGridViewContentAlignment align = DataGridViewContentAlignment.MiddleRight)
        {
            _grid.Columns.Add(name, name);
            _grid.Columns[^1].Width = width;
            _grid.Columns[^1].SortMode = DataGridViewColumnSortMode.NotSortable;
            _grid.Columns[^1].DefaultCellStyle.Alignment = align;
        }
        Col("场景", 140, DataGridViewContentAlignment.MiddleLeft);
        // 「语料」列已删：场景名本身以语料开头，信息重复且 62px 还放不下「随机四位数」
        Col("题面tok", 56);
        Col("出tok", 46);   // 实际完成中位（非上限）
        Col("并发", 44);    // 38→44：8pt 两汉字 + 左右各 4px Padding 需 ≥40px，否则表头截成「并…」
        Col("轮数", 44);
        Col("TTFT中位ms", 72);
        Col("prefill中位", 72);
        Col("decode中位", 72);
        Col("decode最优", 66);
        Col("decodeP95", 66);
        Col("投机接受", 100);
        Col("cache%", 48);
        // 备注列固定宽（原来 Fill：把剩余宽度全吸收，总宽永远等于视口 → 横向滚动条永远不出现）。
        // 全文靠 Tooltip 看，这里 240 够放常见备注。
        _grid.Columns.Add("备注", "备注");
        _grid.Columns[^1].Width = 240;
        _grid.Columns[^1].SortMode = DataGridViewColumnSortMode.NotSortable;
        _grid.Columns[^1].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
    }

    private static Button MakeBtn(string text, int w, Color bg, Color fg, Color bd) => new()
    {
        Text = text, Size = new Size(w, 28),
        FlatStyle = FlatStyle.Flat, BackColor = bg, ForeColor = fg,
        Font = new Font("Microsoft YaHei UI", 9.5F),   // 9→9.5：对齐主窗按钮字号
    };

    private static void StyleNum(NumericUpDown n)
    {
        n.BackColor = Surface; n.ForeColor = TextC; n.BorderStyle = BorderStyle.FixedSingle;
        n.Font = UiFont;
    }
}
