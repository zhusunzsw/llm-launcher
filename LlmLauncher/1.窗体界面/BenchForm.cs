using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using LlmLauncher.Core;

namespace LlmLauncher;

/// <summary>独立测速窗口（点主窗「测速」进入）：三级基准矩阵（快测/标准测/全面测）的
/// 选项、过程日志、结果表与逐段速度曲线都在这里，不打扰主窗。
/// 纯代码建窗体（同 EnvDialog 先例，不另写 Designer 文件）。</summary>
public sealed class BenchForm : Form
{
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

    // 依赖（构造时注入）
    private readonly LauncherService _launch;        // 订阅 LogLine 喂引擎控制台行
    private readonly string _host;
    private readonly int _port;
    private readonly string _engineDisplay;
    private readonly string _engineName;             // 判 llama 系（发 stream_options）
    private readonly string _modelDisplay;
    private readonly string? _apiKey;               // 启动参数里的 --api-key；null = 引擎未开鉴权
    private readonly BenchmarkConfig _cfg;           // config「测速」节点
    private readonly string _appRoot;                // bench-history.csv 落点
    private readonly BenchmarkService _svc = new();  // 引擎行收集器（窗体持有，跨次运行复用）

    private readonly List<BenchScenarioResult> _results = new();
    private IReadOnlyList<(double AtTok, double TokS)>? _curve;
    private BenchmarkRunner? _runner;
    private bool _running;
    private bool _forceClose;                    // 主窗重建路径关窗：跳过「还在跑」确认
    private readonly int _kvPool;                     // capacity 行解析结果（找不到 = 默认 16384）
    private bool _kvFromEngine;

    /// <summary>测速结束时的通知（标题, 正文）。主窗接上自己的托盘图标来弹；没人接就静默跳过。</summary>
    public event Action<string, string>? Notify;

    // 过程日志行数封顶（同主窗 LogBox 策略）：L3 全面测 30 分钟+，日志无上限会把
    // RichTextBox 越堆越卡（AppendText + ScrollToCaret 随文本量变慢）
    private const int MaxLogLines = 2000;
    private const int LogTrimChunk = 200;        // 一次多裁几行，摊还前部删除的搬移成本
    private int _logLineCount;                   // RichTextBox 没有内建行数上限，自己记账

    // 控件
    private readonly RadioButton _rbFast = new() { Text = "快测", AutoSize = true };
    private readonly RadioButton _rbStd  = new() { Text = "标准测", AutoSize = true };
    private readonly RadioButton _rbFull = new() { Text = "全面测", AutoSize = true };
    private readonly NumericUpDown _rounds = new() { Minimum = 1, Maximum = 10, Value = 3, Width = 52 };
    private readonly Button _runBtn   = MakeBtn("开始", 96, StartBg, TextC, StartBd);
    private readonly Button _stopBtn  = MakeBtn("停止", 70, Surface, RedC, StopBd);
    private readonly Button _histBtn  = MakeBtn("打开历史CSV", 108, Surface, TextC, BorderC);
    private readonly Label _statusLbl = new() { AutoSize = true, AutoEllipsis = true, ForeColor = DimC };

    // 选项区标签：x/y 由 LayoutOptionRows() 在 OnLoad 里按实测宽度流式排（原因见该方法注释）
    private readonly Label _lblLevel  = new() { Text = "级别", AutoSize = true, ForeColor = DimC };
    private readonly Label _lblRounds = new() { Text = "轮数", AutoSize = true, ForeColor = DimC };
    private readonly Label _lblCorpus = new() { Text = "语料", AutoSize = true, ForeColor = DimC };
    private readonly Label _lblLadder = new() { Text = "长度阶梯", AutoSize = true, ForeColor = DimC };
    private readonly Label _lblConc   = new() { Text = "并发", AutoSize = true, ForeColor = DimC };
    private readonly Label _lvlHint = new()
    {
        AutoSize = true, ForeColor = DimC, Font = SmallFont,
        Text = "快测≈1分钟 · 标准测≈5-10分钟 · 全面测 30 分钟以上（含长预填，别中途关引擎）",
    };
    private readonly Label _concHint = new()
    {
        AutoSize = true, ForeColor = DimC, Font = SmallFont,
        Text = "仅全面测可用 · 并发受引擎 --max-concurrency 限制时为串行排队",
    };

    private readonly CheckBox _ckCount = new() { Text = "数数字", AutoSize = true, Checked = true };
    private readonly CheckBox _ckRand  = new() { Text = "随机四位数", AutoSize = true, Checked = true };
    private readonly CheckBox _ckProse = new() { Text = "散文", AutoSize = true, Checked = true };
    private readonly CheckBox _ckCustom = new() { Text = "自定义", AutoSize = true };
    private readonly CheckBox _ck128  = new() { Text = "pp128", AutoSize = true };
    private readonly CheckBox _ck4k   = new() { Text = "pp4k", AutoSize = true, Checked = true };
    private readonly CheckBox _ck16k  = new() { Text = "pp16k", AutoSize = true, Checked = true };
    private readonly CheckBox _ck64k  = new() { Text = "pp64k", AutoSize = true };
    private readonly CheckBox _ckShort = new() { Text = "短出128", AutoSize = true, Checked = true };
    private readonly CheckBox _ckCc2 = new() { Text = "×2路", AutoSize = true, Checked = true };
    private readonly CheckBox _ckCc4 = new() { Text = "×4路", AutoSize = true, Checked = true };
    private readonly CheckBox _ckCc8 = new() { Text = "×8路", AutoSize = true };
    private readonly CheckBox _ckReuse  = new() { Text = "复用测试", AutoSize = true, Checked = true };
    private readonly CheckBox _ckPaging = new() { Text = "超窗换页", AutoSize = true, Checked = true };
    private readonly CheckBox _ckGpu    = new() { Text = "GPU采样", AutoSize = true, Checked = true };

    private readonly RichTextBox _log = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, WordWrap = false, DetectUrls = false,
        BackColor = Well, ForeColor = CInfo, BorderStyle = BorderStyle.None, Font = MonoFont,
    };
    private readonly DataGridView _grid = new();
    private readonly ToolTip _tip = new();
    private readonly Panel _curvePanel = new() { Dock = DockStyle.Fill, BackColor = Well };
    private readonly Label _curveTitle = new() { AutoSize = true, ForeColor = DimC, Font = BoldFont };

    private string HistoryPath => Path.Combine(_appRoot, "bench-history.csv");

    public BenchForm(LauncherService launch, string host, int port, string engineName, string engineDisplay,
                     string modelDisplay, BenchmarkConfig cfg, string appRoot, string[] existingLog,
                     string? apiKey = null)
    {
        _launch = launch;
        _host = host; _port = port;
        _engineName = engineName; _engineDisplay = engineDisplay;
        _modelDisplay = modelDisplay;
        _apiKey = apiKey;
        _cfg = cfg; _appRoot = appRoot;

        // 引擎历史行先喂给收集器（capacity 行在启动期就打过了，窗体后开拿不到实时行）
        foreach (var l in existingLog) _svc.OfferEngineLine(l);
        var kv = BenchmarkService.ParseKvCapacity(_svc.SnapshotLines());
        _kvPool = kv ?? 16384;
        _kvFromEngine = kv != null;

        Text = $"测速 — {_engineDisplay} · {_modelDisplay}";
        StartPosition = FormStartPosition.CenterParent;
        Font = UiFont;
        BackColor = FormBg;
        ForeColor = TextC;
        ClientSize = new Size(1080, 760);
        MinimumSize = new Size(880, 540);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);

        BuildUi();
        _rounds.Value = Math.Clamp(_cfg.Rounds, 1, 10);   // config「测速.rounds」；UI 可临时调
        UpdateLevelEnable();

        _launch.LogLine += OnEngineLine;
        FormClosing += OnFormClosing;
        FormClosed += (_, _) => _launch.LogLine -= OnEngineLine;

        _runBtn.Click += OnRunClick;
        _stopBtn.Click += (_, _) => { _runner?.Stop(); SetStatus("正在停止（当前请求收尾后结束）…", CWarn); };
        _histBtn.Click += OnHistClick;
        _rbFast.CheckedChanged += (_, _) => UpdateLevelEnable();
        _rbStd.CheckedChanged  += (_, _) => UpdateLevelEnable();
        _rbFull.CheckedChanged += (_, _) => UpdateLevelEnable();
        _grid.SelectionChanged += OnGridSelectionChanged;
        _curvePanel.Paint += OnCurvePaint;

        AppendLog($"就绪：http://{_host}:{_port} · KV 池 {_kvPool:N0} tok（{_kvFromEngineOrDefault()}"
                + $" · 轮数 {(int)_rounds.Value}（预热 1 轮自动丢弃）· 语料口径 = 数数字可预测 / 随机数不可预测 / 散文居中");
    }

    private string _kvFromEngineOrDefault() => _kvFromEngine ? "取自 capacity 行" : "默认值，capacity 行未见";

    // ================= UI 构建 =================

    private void BuildUi()
    {
        var top = new Panel { Dock = DockStyle.Top, Height = 140, BackColor = FormBg };

        // 第 1~3 行：这里只挂控件，x 全交给 OnLoad 的 LayoutOptionRows() 按实测宽度流式排。
        // 绝不写死坐标——历史 bug：坐标是按 96dpi 手排的，125%/150% 屏上 AutoSize 宽度随字体涨
        // 25%~50%，写死的 x 不涨 → 8px 间距被吃光，勾选框互相盖住（「散文」只剩一条缝）。
        _rbStd.Checked = true;
        StyleNum(_rounds);
        if (string.IsNullOrWhiteSpace(_cfg.Prompt)) _ckCustom.Enabled = false;   // 没配自定义语料就没这项

        // 第 4 行：按钮 + 状态（面板高 140：三按钮统一 28 高 @ y=106，底边 134 + 6px 余量）
        _runBtn.Size = new Size(96, 28); _runBtn.Location = new Point(16, 106);
        _stopBtn.Size = new Size(70, 28); _stopBtn.Location = new Point(120, 106);
        _histBtn.Size = new Size(108, 28); _histBtn.Location = new Point(198, 106);
        _statusLbl.Location = new Point(330, 110);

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
        logPanel.Controls.Add(_log);       // Fill 先加
        logPanel.Controls.Add(logHead);    // Top 后加
        logPanel.Controls.Add(logSep);     // Top 最末 = 最先停靠 = 区顶 1px 分隔线

        // 结果表
        BuildGrid();

        // 曲线区：标题同样独立 Top 停靠条
        var curveWrap = new Panel { Dock = DockStyle.Bottom, Height = 188, BackColor = FormBg };
        var curveHead = new Panel { Dock = DockStyle.Top, Height = 24, BackColor = FormBg };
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

        _stopBtn.ForeColor = DimC;   // 未运行时灰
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

        // 备注列全文用 Tooltip 展示（⚠ 警告文本最长 40+ 字符，列宽放不下）。
        // 每次进入单元格都显式 SetToolTip（非备注列传 null 清空）：
        // 若只在「备注」时设、其它时候不清，旧提示会残留到超时（默认 500ms），
        // 快速在多个备注行之间移动时会出现提示框残留/叠影，看似重复。
        _grid.CellMouseEnter += (_, e) =>
        {
            var val = (e.RowIndex >= 0 && _grid.Columns[e.ColumnIndex].Name == "备注")
                ? _grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Value?.ToString()
                : null;
            _tip.SetToolTip(_grid, val);
        };
        _grid.CellMouseLeave += (_, _) => _tip.SetToolTip(_grid, null);
    }

    // ================= 布局（OnLoad 里按实测尺寸排，不写死缩放坐标） =================

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        FitToWorkArea();
        LayoutGridArea();
        LayoutOptionRows();
        // 状态文案满时截断成省略号，别顶出面板右边缘（原 AutoSize 无上限，长文案一路往右顶）
        _statusLbl.MaximumSize = new Size((int)Math.Round(560 * DeviceDpi / 96f), 0);
    }

    /// <summary>把窗口夹进当前显示器工作区：1080x760 是 96dpi 逻辑值，高缩放小屏（1080p@150%
    /// 工作区仅约 1280x672）放不下，整窗被屏幕边/任务栏裁掉，底部曲线区先遭殃。</summary>
    private void FitToWorkArea()
    {
        var wa = Screen.FromPoint(Location).WorkingArea;
        var w = Math.Clamp(ClientSize.Width, MinimumSize.Width, Math.Max(MinimumSize.Width, wa.Width - 16));
        var h = Math.Clamp(ClientSize.Height, MinimumSize.Height, Math.Max(MinimumSize.Height, wa.Height - 16));
        if (w != ClientSize.Width || h != ClientSize.Height) ClientSize = new Size(w, h);
    }

    /// <summary>结果表固定为「表头 + 6 行」高（表头高与行高随 DPI 变，必须实测后再定，用户要求
    /// 一次能看全 6 行）。省下的高度全部还给过程日志（日志 Dock.Fill）。</summary>
    private void LayoutGridArea()
    {
        _grid.CreateControl();                 // 先建句柄：确保表头高已按实际 DPI 定下来再读
        var sixRows = _grid.ColumnHeadersHeight + 6 * _grid.RowTemplate.Height + 1;
        if (_grid.Parent is { } wrap)
            wrap.Height = Math.Max(sixRows, (int)Math.Round(143 * DeviceDpi / 96f));  // 143 = 96dpi 下「表头+6行」
    }

    /// <summary>选项区三行只固定 y，x = 上一控件右边缘 + 间距（间距随 DPI 缩放）。宽度取控件自己的
    /// AutoSize 实测值，所以任意 DPI 下都不会重叠。</summary>
    private void LayoutOptionRows()
    {
        var sf = DeviceDpi / 96f;

        void Row(params (Control C, int Y)[] items)
        {
            var x = (int)Math.Round(16 * sf);
            var gap = (int)Math.Round(8 * sf);
            foreach (var (c, y) in items) { c.Location = new Point(x, y); x = c.Right + gap; }
        }

        Row((_lblLevel, 15), (_rbFast, 11), (_rbStd, 11), (_rbFull, 11), (_lblRounds, 15), (_rounds, 11), (_lvlHint, 15));
        Row((_lblCorpus, 47), (_ckCount, 43), (_ckRand, 43), (_ckProse, 43), (_ckCustom, 43), (_lblLadder, 47),
            (_ck128, 43), (_ck4k, 43), (_ck16k, 43), (_ck64k, 43), (_ckShort, 43));
        Row((_lblConc, 79), (_ckCc2, 75), (_ckCc4, 75), (_ckCc8, 75), (_ckReuse, 75), (_ckPaging, 75),
            (_ckGpu, 75), (_concHint, 79));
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

    private void UpdateLevelEnable()
    {
        var std = _rbStd.Checked || _rbFull.Checked;
        var full = _rbFull.Checked;
        foreach (var c in new Control[] { _ckCount, _ckRand, _ckProse, _ckCustom, _ck128, _ck4k, _ck16k, _ck64k, _ckShort })
            c.Enabled = std;
        foreach (var c in new Control[] { _ckCc2, _ckCc4, _ckCc8, _ckReuse, _ckPaging, _ckGpu })
            c.Enabled = full;
    }

    // ================= 运行 =================

    private void OnRunClick(object? s, EventArgs e)
    {
        if (_running) return;

        var o = new BenchOptions
        {
            Level = _rbFast.Checked ? BenchLevel.Fast : _rbStd.Checked ? BenchLevel.Standard : BenchLevel.Full,
            Rounds = (int)_rounds.Value,
            CustomPrompt = _cfg.Prompt ?? "",
            MaxTokens = _cfg.MaxTokens,
            TimeoutSeconds = _cfg.TimeoutSeconds,
            ReasoningEffort = string.IsNullOrWhiteSpace(_cfg.ReasoningEffort) ? "" : _cfg.ReasoningEffort,
            SendStreamOptions = _engineName.Contains("llama", StringComparison.OrdinalIgnoreCase),
            KvPoolTokens = _kvPool,
            EngineDisplay = _engineDisplay,
            ModelDisplay = _modelDisplay,
            AppRoot = _appRoot,
            HistoryRuns = _cfg.HistoryRuns,   // 0 = 不裁（config 显式关掉）
        };
        if (_ckCount.Checked) o.Corpora.Add(BenchCorpus.Counting);
        if (_ckRand.Checked) o.Corpora.Add(BenchCorpus.RandomDigits);
        if (_ckProse.Checked) o.Corpora.Add(BenchCorpus.Prose);
        if (_ckCustom.Checked && _ckCustom.Enabled) o.Corpora.Add(BenchCorpus.Custom);
        if (_ck128.Checked) o.LadderTokens.Add(128);
        if (_ck4k.Checked) o.LadderTokens.Add(4096);
        if (_ck16k.Checked) o.LadderTokens.Add(16384);
        if (_ck64k.Checked) o.LadderTokens.Add(65536);
        o.ShortOut = _ckShort.Checked;
        if (_ckCc2.Checked) o.Concurrency.Add(2);
        if (_ckCc4.Checked) o.Concurrency.Add(4);
        if (_ckCc8.Checked) o.Concurrency.Add(8);
        o.ReuseTest = _ckReuse.Checked;
        o.PagingTest = _ckPaging.Checked;
        o.GpuSample = _ckGpu.Checked;

        if (o.Level != BenchLevel.Fast && o.Corpora.Count == 0 && o.LadderTokens.Count == 0)
        {
            MessageBox.Show(this, "至少勾一个语料或长度阶梯。", "没有可跑的场景", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _running = true;
        _runBtn.ForeColor = DimC;
        _stopBtn.ForeColor = RedC;
        SetStatus("测速中…（可随时停止，当前请求收尾后结束）", CWarn);
        AppendLog($"[开始] {_engineDisplay} · {_modelDisplay} · 级别 {o.Level} · max_tokens {o.MaxTokens} · "
                + $"reasoning_effort {(o.ReasoningEffort.Length == 0 ? "不发" : o.ReasoningEffort)} · 超时 {o.TimeoutSeconds}s");

        _runner = new BenchmarkRunner(_svc, _host, _port, _cfg.Model ?? "", _apiKey);
        _runner.LogLine += l => Ui(() => AppendLog(l));
        _runner.ScenarioDone += r => Ui(() => AddRow(r));
        _runner.AllDone += rows => Ui(() => FinishRun(rows));
        Task.Run(() => _runner.Run(o));
    }

    private void FinishRun(IReadOnlyList<BenchScenarioResult> rows)
    {
        _running = false;
        _runBtn.ForeColor = TextC;
        _stopBtn.ForeColor = DimC;
        var ok = rows.Count(r => !r.Failed && !r.Cancelled);
        var fail = rows.Count(r => r.Failed);
        // GPU 摘要只在日志「全部结束」行完整呈现一次；状态栏只留短结论，不再重复
        SetStatus($"结束：{ok} 个场景有效{(fail > 0 ? $" · {fail} 个失败" : "")}", fail > 0 ? RedC : GreenC);

        // L3 是 30 分钟以上的长跑，用户十有八九已经切走或最小化 —— 结束时给一个不必盯着看也知道的通知。
        // 主窗已有托盘图标（MainForm.SetupTray），这里只借它弹气泡，不新建 NotifyIcon、不引 P/Invoke。
        Notify?.Invoke("测速结束", $"「{_modelDisplay}」{ok} 个场景有效"
            + (fail > 0 ? $"，{fail} 个失败" : string.Empty));
    }

    private void OnHistClick(object? s, EventArgs e)
    {
        if (!File.Exists(HistoryPath))
        {
            MessageBox.Show(this, $"还没有历史记录（跑一次测速后生成）：\n{HistoryPath}",
                "bench-history.csv", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(HistoryPath) { UseShellExecute = true });
            SetStatus("已打开历史 CSV", DimC);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "打开失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // ================= 结果表 / 曲线 =================

    private void AddRow(BenchScenarioResult r)
    {
        _results.Add(r);

        // 进度：L3 全面测半小时以上，「第 N/M 个场景」是判断还要等多久的唯一依据
        var total = _runner?.ScenarioTotal ?? 0;
        if (total > 0) SetStatus($"测速中… 第 {_results.Count}/{total} 个场景", CWarn);

        var idx = _grid.Rows.Add(
            r.Name,
            F(r.PromptTokens, "N0"),
            // 实际完成中位（早停时远小于上限，一眼看出未跑满），无数据时退回上限
            F(r.CompletionMed >= 0 ? r.CompletionMed : r.OutTokens, "N0"),
            r.Concurrency > 1 ? "×" + r.Concurrency : "1",
            r.Rounds > 0 ? r.Rounds.ToString() : "-",
            F(r.TtftMed, "N0"),
            F(r.PrefillMed, "N0"),
            F(r.DecodeMed, "N0"),
            F(r.DecodeBest, "N0"),
            F(r.DecodeP95, "N0"),
            r.SpecAccepted,
            r.CachePct >= 0 ? F(r.CachePct, "N1") : "-",
            r.Failed ? "失败：" + r.Error : r.Cancelled ? "已取消" : r.Notes);
        var row = _grid.Rows[idx];
        if (r.Failed) row.DefaultCellStyle.ForeColor = RedC;
        else if (r.Cancelled) row.DefaultCellStyle.ForeColor = DimC;
        else if (r.Notes.Contains('⚠')) row.Cells["备注"].Style.ForeColor = CWarn;
        _grid.FirstDisplayedScrollingRowIndex = idx;   // 跟随最新行
    }

    private static string F(double v, string fmt) => v < 0 ? "-" : v.ToString(fmt);

    private void OnGridSelectionChanged(object? s, EventArgs e)
    {
        var idx = _grid.CurrentRow?.Index ?? -1;
        if (idx >= 0 && idx < _results.Count)
        {
            _curve = _results[idx].Curve;
            _curveTitle.Text = $"decode 逐段速度 — {_results[idx].Name}（每 50 token 一段，能看出换页塌陷/收尾掉速）";
        }
        _curvePanel.Invalidate();
    }

    private void OnCurvePaint(object? s, PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var w = _curvePanel.ClientSize.Width;
        var h = _curvePanel.ClientSize.Height;
        using (var bg = new SolidBrush(Well)) g.FillRectangle(bg, 0, 0, w, h);
        using (var border = new Pen(BorderC, 1)) g.DrawRectangle(border, 0, 0, w - 1, h - 1);

        if (_curve == null || _curve.Count < 2)
        {
            using var dim = new SolidBrush(DimC);
            g.DrawString("选中上方结果行，这里画该场景中位轮的逐段 decode 速度（tok/s @ token 位）", SmallFont, dim, 12, h / 2 - 8);
            return;
        }

        const int padL = 52, padR = 14, padT = 12, padB = 24;
        var maxTok = _curve.Max(p => p.TokS);
        var minTok = Math.Max(0, _curve.Min(p => p.TokS) * 0.85);
        var maxAt = _curve[^1].AtTok;
        var span = Math.Max(maxTok - minTok, 1e-6);
        double X(double at) => padL + at / maxAt * (w - padL - padR);
        double Y(double v) => padT + (1 - (v - minTok) / span) * (h - padT - padB);

        // 横向网格（3 档）+ 刻度；单位「tok/s」紧跟顶刻度值右侧，不再与顶刻度叠压
        using (var gridPen = new Pen(BorderC, 1) { DashStyle = DashStyle.Dot })
        using (var dimBrush = new SolidBrush(DimC))
        {
            for (var i = 0; i <= 2; i++)
            {
                var v = minTok + span * i / 2;
                var y = (float)Y(v);
                g.DrawLine(gridPen, padL, y, w - padR, y);
                g.DrawString(v.ToString("N0"), SmallFont, dimBrush, 4, y - 7);
            }
            var topV = (minTok + span).ToString("N0");
            g.DrawString("tok/s", SmallFont, dimBrush,
                4 + (float)g.MeasureString(topV, SmallFont).Width + 4, (float)Y(minTok + span) - 7);
            g.DrawString("0", SmallFont, dimBrush, padL - 8, h - padB + 6);
            var atLabel = maxAt.ToString("N0") + " tok";
            g.DrawString(atLabel, SmallFont, dimBrush, w - padR - (atLabel.Length * 6), h - padB + 6);
        }

        // 中位参考线（全程均值口径的 decode 中位）+ 右上角图例
        var med = _curve.Average(p => p.TokS);
        using (var medPen = new Pen(CWarn, 1) { DashStyle = DashStyle.Dash })
        {
            var y = (float)Y(med);
            g.DrawLine(medPen, padL, y, w - padR, y);
            // 图例：虚线样条 + 文字（右上角，不与任何刻度/标签重叠）
            g.DrawLine(medPen, w - padR - 92, 9, w - padR - 72, 9);
            using var warnBrush = new SolidBrush(CWarn);
            g.DrawString("decode 均值", SmallFont, warnBrush, w - padR - 68, 3);
        }

        var pts = _curve.Select(p => new PointF((float)X(p.AtTok), (float)Y(p.TokS))).ToArray();
        using (var linePen = new Pen(GreenC, 1.8f)) g.DrawLines(linePen, pts);
        using (var ptBrush = new SolidBrush(GreenC))
            g.FillEllipse(ptBrush, pts[^1].X - 2.5f, pts[^1].Y - 2.5f, 5, 5);
    }

    // ================= 日志 / 状态 / 线程 =================

    private void OnEngineLine(string line) => _svc.OfferEngineLine(line);   // 后台线程，收集器自带锁

    private void AppendLog(string line)
    {
        _log.SelectionStart = _log.TextLength;
        _log.SelectionColor = Classify(line);
        _log.AppendText(line + Environment.NewLine);
        _logLineCount++;

        // 按行批量裁切（同主窗）：一次删最旧 200 行。ReadOnly 的 RichTextBox 会吞掉
        // SelectedText=""（实测置空无效），删除期间临时摘掉 ReadOnly，删完立刻恢复。
        if (_logLineCount >= MaxLogLines)
        {
            var keep = MaxLogLines - LogTrimChunk;
            var cut  = _log.GetFirstCharIndexFromLine(_logLineCount - keep);
            if (cut > 0)
            {
                var readOnly = _log.ReadOnly;
                _log.ReadOnly = false;
                _log.Select(0, cut);
                _log.SelectedText = string.Empty;
                _log.ReadOnly = readOnly;
                _logLineCount = keep;
            }
        }

        _log.SelectionStart = _log.TextLength;
        _log.ScrollToCaret();
    }

    private static Color Classify(string line) =>
        line.Contains("失败") || line.Contains("✗") || line.Contains("error", StringComparison.OrdinalIgnoreCase) ? RedC
        : line.Contains("⚠") || line.Contains("取消") ? CWarn
        : line.Contains("结束") || line.Contains("复用生效") ? GreenC
        : CInfo;

    private void SetStatus(string text, Color color)
    {
        _statusLbl.Text = text;
        _statusLbl.ForeColor = color;
    }

    private void Ui(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired) BeginInvoke(action);
        else action();
    }

    /// <summary>主窗在引擎重启后重建测速窗前调用：跳过「还在跑」确认，直接停 Runner 并关窗。
    /// （后台 Task 的回调经 Ui() 检查 IsDisposed，关窗后自动成为 no-op，不会踩已释放控件。）</summary>
    public void CloseForRecreate()
    {
        _forceClose = true;
        _runner?.Stop();
        Close();
    }

    private void OnFormClosing(object? s, FormClosingEventArgs e)
    {
        if (_forceClose) return;                 // 重建路径直接关（Runner 已在 CloseForRecreate 里 Stop）
        if (!_running) return;
        var r = MessageBox.Show(this, "测速还在跑，关闭窗口将停止它。继续？", "测速运行中",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (r != DialogResult.Yes) { e.Cancel = true; return; }
        _runner?.Stop();
    }
}
