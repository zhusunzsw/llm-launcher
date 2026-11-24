using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using LlmLauncher.Core;

namespace LlmLauncher;

/// <summary>独立测速窗口（点主窗「测速」进入）：三级基准矩阵（快测/标准测/全面测）的
/// 选项、过程日志、结果表与逐段速度曲线都在这里，不打扰主窗。
/// 界面（配色/字体/控件/布局）全在 BenchForm.Designer.cs，本文件只管功能。</summary>
public sealed partial class BenchForm : Form
{
    // 依赖（构造时注入）
    private readonly LauncherService _launch;        // 运行身份校验；引擎行由 Hub 查询
    private readonly string _host;                   // 以下快照字段全部一次性取自 LaunchPlan
    private readonly int _port;
    private readonly string _engineDisplay;
    private readonly bool _supportsStreamUsage;       // explicit engine capability, not log-family inference
    private readonly string _modelDisplay;
    private readonly string _parameterTier;
    private readonly string _launchFingerprint;
    private readonly string? _apiKey;               // 启动参数里的 --api-key；null = 引擎未开鉴权
    private readonly BenchmarkConfig _cfg;           // config「测速」节点
    private readonly string _appRoot;                // bench-history.csv 落点
    private readonly BenchmarkService _svc;          // 按本窗 RunId 查询 Hub，不保存第二份原文
    private readonly object _sessionGate = new();

    private readonly List<BenchScenarioResult> _results = new();
    private IReadOnlyList<(double AtTok, double TokS)>? _curve;
    // 历史趋势：同一场景在 bench-history.csv 里历次运行的 decode 中位（按时间正序）。
    // 只画同一引擎+模型+场景 —— 换模型/换档的数据混在一条线里没有可比性。
    private List<(DateTime At, double TokS)>? _trend;
    private BenchmarkRunner? _runner;
    private CancellationTokenSource? _readyCts;   // 等待服务就绪期间点「停止」用；此时 runner 还没创建
    private bool _running;
    private bool _forceClose;                    // 主窗重建路径关窗：跳过「还在跑」确认
    private bool _invalid;                       // 本窗对应的引擎会话已失效；失效后禁止再开跑
    private string _invalidReason = "";
    private bool _invalidUiApplied;
    private readonly int _kvPool;                     // capacity 行解析结果（找不到 = 默认 16384）
    private bool _kvFromEngine;

    // 结果表列宽的 96dpi 逻辑值（首次布局时从 Designer 建好的列宽抄下来），以及上次缩放系数。
    // DataGridView 的列宽是显式像素值，不会跟着 AutoScaleMode.Dpi 涨，只能在 LayoutGridArea 里自己乘。
    private double[] _colWidth96 = Array.Empty<double>();
    private double _gridScale;

    /// <summary>测速结束时的通知（标题, 正文）。主窗接上自己的托盘图标来弹；没人接就静默跳过。</summary>
    public event Action<string, string>? Notify;

    /// <summary>本测速窗绑定的引擎会话；只接受同 RunId 的日志。</summary>
    public long RunId { get; }

    // 过程日志行数封顶（同主窗 LogBox 策略）：L3 全面测 30 分钟+，日志无上限会把
    // RichTextBox 越堆越卡（AppendText + ScrollToCaret 随文本量变慢）
    private const int MaxLogLines = 2000;
    private const int LogTrimChunk = 200;        // 一次多裁几行，摊还前部删除的搬移成本
    private const int ReadyWaitSeconds = 120;    // 测速前等待服务就绪的上限
    private const int ReadyPollMs = 1000;        // 每秒探测一次 /v1/models
    private int _logLineCount;                   // RichTextBox 没有内建行数上限，自己记账

    private string HistoryPath => Path.Combine(_appRoot, "bench-history.csv");

    public BenchForm(LauncherService launch, long runId, LaunchPlan plan, BenchmarkConfig cfg, string appRoot)
    {
        if (plan is null) throw new ArgumentNullException(nameof(plan));
        if (plan.Endpoint is not { } endpoint || string.IsNullOrWhiteSpace(endpoint.Host)
            || endpoint.Port is < 1 or > 65535)
        {
            throw new ArgumentException("测速需要启动计划里包含有效 host/port 端点。", nameof(plan));
        }

        _launch = launch;
        RunId = runId;
        _svc = new BenchmarkService(launch.Output, runId);
        _host = endpoint.Host; _port = endpoint.Port;
        _supportsStreamUsage = plan.Capabilities.SupportsStreamUsage;
        _engineDisplay = plan.EngineDisplay;
        _modelDisplay = plan.ModelDisplay;
        _parameterTier = plan.ParameterTier;
        _launchFingerprint = plan.LaunchFingerprint;
        _apiKey = plan.ApiKey;
        _cfg = cfg; _appRoot = appRoot;

        var output = _launch.Output.Snapshot();
        var kvCapacity = output.RunId == runId ? output.KvCapacity : null;
        _kvPool = kvCapacity ?? 16384;
        _kvFromEngine = kvCapacity != null;

        InitializeComponent();

        Text = $"测速 — {_engineDisplay} · {_modelDisplay}";   // 随注入的引擎/模型变，不能放 Designer
        _rounds.Value = Math.Clamp(_cfg.Rounds, 1, 10);        // config「测速.rounds」；UI 可临时调
        if (string.IsNullOrWhiteSpace(_cfg.Prompt)) _ckCustom.Enabled = false;   // 没配自定义语料就没这项
        UpdateLevelEnable();

        FormClosing += OnFormClosing;

        _runBtn.Click += OnRunClick;
        _stopBtn.Click += (_, _) =>
        {
            if (IsInvalid)
            {
                SetStatus("本测速会话已失效：" + GetInvalidReason(), RedC);
                return;
            }
            CancelActiveWork();     // 还在等服务就绪（runner 未创建）时也要能停
            SetStatus("正在停止（当前请求收尾后结束）…", CWarn);
        };
        _histBtn.Click += OnHistClick;
        _trendBtn.Click += (_, _) => ToggleTrend();
        _rbFast.CheckedChanged += (_, _) => UpdateLevelEnable();
        _rbStd.CheckedChanged  += (_, _) => UpdateLevelEnable();
        _rbFull.CheckedChanged += (_, _) => UpdateLevelEnable();
        _grid.SelectionChanged += OnGridSelectionChanged;
        _curvePanel.Paint += OnCurvePaint;

        // 缩放时整棵子树全量重绘。这两块的自绘内容是「按当前 ClientSize 全幅重算」的（表格空态文案居中、
        // 曲线网格线按宽度铺满），而 Windows 缩放窗口只把新露出的那条带标为待重绘 → 旧位置的内容没人擦，
        // 屏幕上留下重影（实测：放大后空态文案停在放大前的中心 x=700，强制重绘才回到 1034）。
        Resize += (_, _) => Invalidate(true);
        // 结果表空态：DataGridView 没有内建占位文案，不画就是一块纯色井，用户不知道这里将来会出什么。
        // 只在 0 行时画，并在 AddRow / Rows.Clear 后 Invalidate。
        _grid.Paint += OnGridPaint;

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

        AppendLog($"就绪：http://{_host}:{_port} · KV 池 {_kvPool:N0} tok（{_kvFromEngineOrDefault()}"
                + $" · 轮数 {(int)_rounds.Value}（预热 1 轮自动丢弃）· 语料口径 = 数数字可预测 / 随机数不可预测 / 散文居中");
    }

    private string _kvFromEngineOrDefault() => _kvFromEngine ? "取自 capacity 行" : "默认值，capacity 行未见";

    // ================= 布局（OnLoad 里按实测尺寸排，不写死缩放坐标） =================

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        FitToWorkArea();
        LayoutGridArea();
        LayoutOptionRows();
        LayoutCurveArea();
        // 状态文案满时截断成省略号，别顶出面板右边缘（原 AutoSize 无上限，长文案一路往右顶）
        _statusLbl.MaximumSize = new Size((int)Math.Round(560 * DeviceDpi / 96f), 0);
        ApplyInvalidRunUi();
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
        // 列宽是 96dpi 逻辑值，这里按实际 DPI 缩放：AutoScaleMode.Dpi 会把 AutoSize 的字体量出来放大，
        // 但 DataGridView 列宽是显式值，不跟着涨 —— 125% 下 8pt 汉字比 96dpi 宽 25%，列头就会截断。
        // 总宽随 DPI 等比涨，与表格本身的缩放一致（多出来的宽度交给横向滚动条）。
        if (_colWidth96.Length == 0)
        {
            _colWidth96 = new double[_grid.Columns.Count];
            for (var i = 0; i < _grid.Columns.Count; i++) _colWidth96[i] = _grid.Columns[i].Width;
        }
        var sf = DeviceDpi / 96f;
        if (Math.Abs(sf - _gridScale) > 0.001)
        {
            _gridScale = sf;
            for (var i = 0; i < _colWidth96.Length && i < _grid.Columns.Count; i++)
                _grid.Columns[i].Width = (int)Math.Round(_colWidth96[i] * sf);
        }
        // 表头高度维持 Auto（字体点数不变、像素高随 DPI 自动涨），不写死：
        // 写死会改动下面「表头 + 6 行」的实测值，而 143 这个数是 docs/ui/aux-forms.md 记过的。
        var sixRows = _grid.ColumnHeadersHeight + 6 * _grid.RowTemplate.Height + 1;
        if (_grid.Parent is { } wrap)
            wrap.Height = Math.Max(sixRows, (int)Math.Round(143 * DeviceDpi / 96f));  // 143 = 96dpi 下「表头+6行」
    }

    /// <summary>还没跑过（结果表 0 行）时把曲线区收到 96px：空井白占 188px 高，而过程日志是
    /// Dock.Fill、更需要高度的一方（用户截图里「日志只有 4 行 + 底下一大块空白」就是这个）。
    /// 有数据立即恢复 188 逻辑像素（标题条 24 + 曲线 164，见 docs/ui/aux-forms.md）。</summary>
    private void LayoutCurveArea()
    {
        if (_curveWrap == null) return;
        _curveWrap.Height = _grid.Rows.Count == 0
            ? (int)Math.Round(96 * DeviceDpi / 96f)
            : (int)Math.Round(188 * DeviceDpi / 96f);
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
            (_concHint, 79));
    }

    private void UpdateLevelEnable()
    {
        var std = _rbStd.Checked || _rbFull.Checked;
        var full = _rbFull.Checked;
        foreach (var c in new Control[] { _ckCount, _ckRand, _ckProse, _ckCustom, _ck128, _ck4k, _ck16k, _ck64k, _ckShort })
            c.Enabled = std;
        foreach (var c in new Control[] { _ckCc2, _ckCc4, _ckCc8, _ckReuse, _ckPaging })
            c.Enabled = full;
    }

    // ================= 运行 =================

    private BenchOptions CollectOptions()
    {
        var o = new BenchOptions
        {
            Level = _rbFast.Checked ? BenchLevel.Fast
                : _rbStd.Checked ? BenchLevel.Standard : BenchLevel.Full,
            Rounds = (int)_rounds.Value,
            CustomPrompt = _cfg.Prompt ?? "",
            MaxTokens = _cfg.MaxTokens,
            TimeoutSeconds = _cfg.TimeoutSeconds,
            ReasoningEffort = string.IsNullOrWhiteSpace(_cfg.ReasoningEffort)
                ? "" : _cfg.ReasoningEffort,
            SendStreamOptions = _supportsStreamUsage,
            KvPoolTokens = _kvPool,
            EngineDisplay = _engineDisplay,
            ModelDisplay = _modelDisplay,
            RequestModel = _cfg.Model ?? "",
            ParameterTier = _parameterTier,
            AppRoot = _appRoot,
            HistoryRuns = _cfg.HistoryRuns,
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
        return o;
    }

    private async void OnRunClick(object? s, EventArgs e)
    {
        if (_running) return;
        if (!CanStartRun(out var unavailable)) { ExplainCannotRun(unavailable); return; }

        // 上一轮结果先清空：_results 与 _grid.Rows 是并行累积的，只增不清会让第二次运行的
        // 表格行数翻倍，OnGridSelectionChanged 用 idx 取 _results 时会取到上一轮的行 → 曲线错位。
        _results.Clear();
        _grid.Rows.Clear();
        _grid.Invalidate();                                        // 回到空态占位文案
        _curve = null;
        _curveTitle.Text = "decode 逐段速度（选中上面的结果行）";   // 同 Designer 初值
        _curvePanel.Invalidate();
        LayoutCurveArea();                                         // 表已清空 → 曲线区收回空态高度

        var o = CollectOptions();

        if (o.Level != BenchLevel.Fast && o.Corpora.Count == 0 && o.LadderTokens.Count == 0)
        {
            MessageBox.Show(this, "至少勾一个语料或长度阶梯。", "没有可跑的场景", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        o.HistoryFingerprint = BenchmarkRunner.RunFingerprint(_launchFingerprint, o);

        _running = true;
        // 「开始」跑起来后手动降级，不用 Enabled=false：SetColorMode(Dark) 的禁用态文字是近黑
        // （#070a0c 压 #238636 仅 4.29 且压 Surface 只有 1.15），看起来像渲染坏了。
        _runBtn.BackColor = Surface;
        _runBtn.ForeColor = DimC;
        _stopBtn.ForeColor = RedC;
        SetStatus("等待服务就绪…", CWarn);
        AppendLog($"[开始] {_engineDisplay} · {_modelDisplay} · 级别 {o.Level} · max_tokens {o.MaxTokens} · "
                + $"reasoning_effort {(o.ReasoningEffort.Length == 0 ? "不发" : o.ReasoningEffort)} · 超时 {o.TimeoutSeconds}s");
        AppendLog($"[就绪探测] GET http://{_host}:{_port}/v1/models · 每秒一次 · 最多等 {ReadyWaitSeconds} 秒");

        // 加载中的引擎常常「端口还没监听 / 还没挂上模型」。不先探活就开跑，场景会在几秒内
        // 全部失败，历史 CSV 只剩一排 0（Basalt 三批全 0 就是这么来的，且看不出原因）。
        using var readyCts = new CancellationTokenSource();
        lock (_sessionGate)
        {
            if (_invalid)
            {
                EndRunUi("", RedC);
                return;
            }
            _readyCts = readyCts;
        }

        BenchProbeResult? probe;
        try
        {
            probe = await WaitForServiceReadyAsync(readyCts.Token);
        }
        finally
        {
            lock (_sessionGate)
            {
                if (ReferenceEquals(_readyCts, readyCts)) _readyCts = null;
            }
        }
        if (IsDisposed) return;                     // 等待期间用户把窗关了

        if (probe == null)
        {
            if (IsInvalid)
            {
                EndRunUi("", RedC);
                return;
            }
            AppendLog("[取消] 未等服务就绪就停止了，本轮不测速");
            EndRunUi("已取消：未等服务就绪", DimC);
            return;
        }
        if (IsInvalid)
        {
            EndRunUi("", RedC);
            return;
        }
        if (!probe.Ready)
        {
            AppendLog("[就绪探测] 失败：" + probe.Reason);
            EndRunUi("服务未就绪：" + probe.Reason, RedC);
            MessageBox.Show(this, probe.Reason, "服务未就绪，未开始测速",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        // Basalt 等 OpenAI 服务要求 chat 请求带 model；config「测速.model」为空时，用 /v1/models 的第一个 id。
        // 否则就绪探测虽然 200，正式请求会直接 404：{"message":"model is required","code":"model_not_found"}。
        var model = string.IsNullOrWhiteSpace(_cfg.Model) ? probe.ModelId ?? "" : _cfg.Model;
        AppendLog(model.Length == 0
            ? "[就绪探测] 服务已就绪，开始跑场景（未配置 model，请求不带 model）"
            : $"[就绪探测] 服务已就绪，开始跑场景（model={model}）");

        // 等待就绪期间主窗可能已经切换/停止引擎。真正开跑前再核对一次，避免拿旧端点污染新一轮数据。
        if (!CanStartRun(out unavailable))
        {
            AppendLog("[不可开始] " + unavailable);
            EndRunUi("无法开始测速：" + unavailable, RedC);
            return;
        }
        SetStatus("测速中…（可随时停止，当前请求收尾后结束）", CWarn);

        var runner = new BenchmarkRunner(_svc, _host, _port, model, _apiKey);
        runner.LogLine += l => Ui(() => AppendLog(l));
        runner.ScenarioDone += r => Ui(() => AddRow(r));
        runner.AllDone += rows => Ui(() => FinishRun(rows));
        lock (_sessionGate)
        {
            if (_invalid)
            {
                runner.Stop();
                EndRunUi("", RedC);
                return;
            }
            _runner = runner;
        }
        _ = Task.Run(() => runner.Run(o));   // 不 await：后台跑完整轮，结束走 AllDone 回调
    }

    /// <summary>测速前等待服务就绪：每秒 GET /v1/models 一次，最多 <see cref="ReadyWaitSeconds"/> 秒。
    /// 连接被拒 / 超时 / 5xx 都可能只是引擎还在加载 → 继续等；401/404 等下去也不会自愈 → 立即返回。
    /// 用户点「停止」时返回 null。</summary>
    private async Task<BenchProbeResult?> WaitForServiceReadyAsync(CancellationToken cancel)
    {
        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        waitCts.CancelAfter(TimeSpan.FromSeconds(ReadyWaitSeconds));
        var sw = Stopwatch.StartNew();
        BenchProbeResult? last = null;
        var lastReason = "";
        try
        {
            while (true)
            {
                var probe = await _svc.ProbeReadyAsync(_host, _port, _apiKey, waitCts.Token);
                if (IsDisposed) return null;
                if (probe.Ready || probe.Permanent) return probe;
                last = probe;
                if (probe.Reason != lastReason)
                {
                    lastReason = probe.Reason;
                    AppendLog("[就绪探测] " + probe.Reason);
                }
                var waited = (int)Math.Min(ReadyWaitSeconds, sw.Elapsed.TotalSeconds);
                SetStatus($"等待服务就绪…（已等 {waited}/{ReadyWaitSeconds} 秒）", CWarn);
                await Task.Delay(ReadyPollMs, waitCts.Token);
                if (IsDisposed) return null;
            }
        }
        catch (OperationCanceledException)
        {
            if (cancel.IsCancellationRequested) return null;                  // 用户点了停止
            AppendLog($"[就绪探测] 已等满 {ReadyWaitSeconds} 秒，仍未就绪");
            return last ?? new BenchProbeResult { Reason = $"等待服务就绪超时（>{ReadyWaitSeconds} 秒）" };
        }
    }

    /// <summary>结束「开始」按钮的测速态，恢复可点样式。正常收尾与未就绪/取消共用。</summary>
    private void EndRunUi(string status, Color color)
    {
        _running = false;
        _stopBtn.ForeColor = DimC;
        if (IsInvalid)
        {
            _runBtn.BackColor = Surface;
            _runBtn.ForeColor = DimC;
            SetStatus("本测速会话已失效：" + GetInvalidReason(), RedC);
            return;
        }
        _runBtn.BackColor = StartBg;      // 与 OnRunClick 的降级成对
        _runBtn.ForeColor = Color.White;
        SetStatus(status, color);
    }

    private void FinishRun(IReadOnlyList<BenchScenarioResult> rows)
    {
        if (IsInvalid)
        {
            EndRunUi("", RedC);
            return;   // 会话失效后只保留失效说明，不能再弹「测速结束」误导用户
        }

        var ok = rows.Count(r => !r.Failed && !r.Cancelled);
        var fail = rows.Count(r => r.Failed);
        EndRunUi($"结束：{ok} 个场景有效{(fail > 0 ? $" · {fail} 个失败" : "")}", fail > 0 ? RedC : GreenC);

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
        LayoutCurveArea();                             // 有数据 → 曲线区恢复满高
        _grid.Invalidate();                            // 撤掉空态占位文案
    }

    private static string F(double v, string fmt) => v < 0 ? "-" : v.ToString(fmt);

    /// <summary>结果表空态占位。DataGridView 的空表格就是一块 Well 色矩形，用户看不出
    /// 「这里将来会一行行出结果」。只在 0 行时画，不干扰正常绘制。</summary>
    private void OnGridPaint(object? s, PaintEventArgs e)
    {
        if (_grid.Rows.Count > 0) return;
        const string hint = "尚未运行 · 点「开始」后每个场景一行结果";
        var sz = e.Graphics.MeasureString(hint, EmptyFont);
        using var b = new SolidBrush(CInfo);
        e.Graphics.DrawString(hint, EmptyFont, b,
            Math.Max(12, (_grid.ClientSize.Width - sz.Width) / 2),
            Math.Max(0, (_grid.ClientSize.Height - sz.Height) / 2));
    }

    private void OnGridSelectionChanged(object? s, EventArgs e)
    {
        var idx = _grid.CurrentRow?.Index ?? -1;
        if (idx >= 0 && idx < _results.Count)
        {
            _trend = null;                       // 点选结果行 = 回到逐段速度视图
            _curve = _results[idx].Curve;
        }
        UpdateCurveTitle();
        _curvePanel.Invalidate();
    }

    private void UpdateCurveTitle()
    {
        var idx = _grid.CurrentRow?.Index ?? -1;
        _curveTitle.Text = idx >= 0 && idx < _results.Count
            ? $"decode 逐段速度 — {_results[idx].Name}（每 50 token 一段，能看出换页塌陷/收尾掉速）"
            : "decode 逐段速度（选中上面的结果行）";
    }

    // ================= 历史趋势（bench-history.csv 同一场景的历次运行） =================

    /// <summary>「历史趋势」是同一块面板的第二个视图：再点一次回到逐段曲线。
    /// 画的是**同一引擎 + 同一模型 + 同一场景**的 decode 中位序列 —— 换模型或换档的数据混进一条线没有可比性。</summary>
    private void ToggleTrend()
    {
        if (_trend != null)
        {
            _trend = null;
            UpdateCurveTitle();
            _curvePanel.Invalidate();
            SetStatus("已回到逐段速度视图", DimC);
            return;
        }

        var row = _grid.CurrentRow?.Index ?? -1;
        if (row < 0 || row >= _results.Count) { SetStatus("先选中一行结果，再看该场景的历次趋势", CWarn); return; }
        var name = _results[row].Name;
        var source = _results[row].Source;
        var fingerprint = _results[row].HistoryFingerprint;
        if (fingerprint.Length == 0)
        {
            SetStatus("该结果行没有运行指纹，无法建立可比趋势", CWarn);
            return;
        }

        List<(DateTime At, double TokS)> pts;
        try { pts = LoadTrend(name, fingerprint, source); }
        catch (Exception ex) { SetStatus("读历史 CSV 失败：" + ex.Message, RedC); return; }
        if (pts.Count < 2)
        {
            SetStatus($"「{name}」同运行指纹/读数来源历史里只有 {pts.Count} 次运行，至少 2 次才画得出趋势" +
                      "（旧 17/19 列行没有完整口径，不混入）", CWarn);
            return;
        }

        _trend = pts;
        _curveTitle.Text =
            $"历史趋势 — {name}（{pts.Count} 次 · {fingerprint} · {source} · decode 中位 tok/s）";
        _curvePanel.Invalidate();
        SetStatus($"历史趋势：{pts.Count} 次运行，最早 {pts[0].At:MM-dd HH:mm}", DimC);
    }

    /// <summary>取本引擎 + 本模型 + 该场景的历次 decode 中位，按时间正序。同一时间戳只留一行。
    /// 表头与坏行靠「第 0 列能解析成时间」自然跳过，不另做列名匹配。</summary>
    private List<(DateTime At, double TokS)> LoadTrend(string scenario, string fingerprint, string source)
    {
        var byStamp = new Dictionary<string, (DateTime At, double TokS)>();
        if (!File.Exists(HistoryPath)) return new();

        foreach (var line in File.ReadAllLines(HistoryPath))
        {
            if (line.Length == 0) continue;
            var c = SplitCsv(line);
            if (c.Count < 20) continue;
            if (!DateTime.TryParseExact(c[0], "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var at)) continue;
            if (c[1] != _engineDisplay || c[2] != _modelDisplay || c[3] != scenario) continue;
            if (c[18] != fingerprint) continue;
            if (c[19] != source) continue;
            if (!double.TryParse(c[10], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v <= 0) continue;
            byStamp[c[0]] = (at, v);
        }

        return byStamp.Values.OrderBy(p => p.At).ToList();
    }

    /// <summary>拆一行 CSV（写入侧 Csv() 会对每格加引号并把内部引号翻倍，所以不能直接 Split(',')）。</summary>
    private static List<string> SplitCsv(string line)
    {
        var cells = new List<string>();
        var sb = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (quoted)
            {
                if (ch == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                    else quoted = false;
                }
                else sb.Append(ch);
            }
            else if (ch == '"') quoted = true;
            else if (ch == ',') { cells.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(ch);
        }
        cells.Add(sb.ToString());
        return cells;
    }

    private void OnCurvePaint(object? s, PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var w = _curvePanel.ClientSize.Width;
        var h = _curvePanel.ClientSize.Height;
        using (var bg = new SolidBrush(Well)) g.FillRectangle(bg, 0, 0, w, h);
        using (var border = new Pen(BorderC, 1)) g.DrawRectangle(border, 0, 0, w - 1, h - 1);

        if (_trend != null) { PaintTrend(g, w, h); return; }

        if (_curve == null || _curve.Count < 2)
        {
            // 空态：文案居中 + 9F/CInfo（原 8F DimC 左对齐，在 1080 宽的井里几乎看不见，
            // 用户看到的是「一块空井」而不是「这里将来会画图」）。
            using var dim = new SolidBrush(CInfo);
            const string hint = "选中上方结果行，这里画该场景中位轮的逐段 decode 速度（tok/s @ token 位）";
            var sz = g.MeasureString(hint, EmptyFont);
            g.DrawString(hint, EmptyFont, dim, (w - sz.Width) / 2, (h - sz.Height) / 2);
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

    /// <summary>历史趋势折线：x = 第几次运行（按时间），y = decode 中位 tok/s。
    /// 与逐段曲线共用同一块面板与配色，不另开窗口。</summary>
    private void PaintTrend(Graphics g, int w, int h)
    {
        var pts = _trend!;
        if (w < 160 || h < 70) return;

        const int padL = 52, padR = 14, padT = 12, padB = 24;
        var maxV = pts.Max(p => p.TokS);
        var minV = Math.Max(0, pts.Min(p => p.TokS) * 0.85);
        var span = Math.Max(maxV - minV, 1e-6);
        double X(int i) => padL + (pts.Count <= 1 ? 0 : (double)i / (pts.Count - 1) * (w - padL - padR));
        double Y(double v) => padT + (1 - (v - minV) / span) * (h - padT - padB);

        using (var gridPen = new Pen(BorderC, 1) { DashStyle = DashStyle.Dot })
        using (var dimBrush = new SolidBrush(DimC))
        {
            for (var i = 0; i <= 2; i++)
            {
                var v = minV + span * i / 2;
                var y = (float)Y(v);
                g.DrawLine(gridPen, padL, y, w - padR, y);
                g.DrawString(v.ToString("N0"), SmallFont, dimBrush, 4, y - 7);
            }
            var topV = (minV + span).ToString("N0");
            g.DrawString("tok/s", SmallFont, dimBrush,
                4 + (float)g.MeasureString(topV, SmallFont).Width + 4, (float)Y(minV + span) - 7);

            // 横轴只有「最早 / 最近」两个时间刻度：点是按运行次序等距排的，不是按时间等距
            var first = pts[0].At.ToString("MM-dd HH:mm");
            var last  = pts[^1].At.ToString("MM-dd HH:mm");
            g.DrawString(first, SmallFont, dimBrush, padL - 4, h - padB + 6);
            g.DrawString(last, SmallFont, dimBrush,
                Math.Max(padL + 4, w - padR - g.MeasureString(last, SmallFont).Width), h - padB + 6);
        }

        var avg = pts.Average(p => p.TokS);
        using (var avgPen = new Pen(CWarn, 1) { DashStyle = DashStyle.Dash })
        {
            var y = (float)Y(avg);
            g.DrawLine(avgPen, padL, y, w - padR, y);
            g.DrawLine(avgPen, w - padR - 92, 9, w - padR - 72, 9);
            using var warnBrush = new SolidBrush(CWarn);
            g.DrawString($"均值 {avg:N0}", SmallFont, warnBrush, w - padR - 68, 3);
        }

        // 最新一次相对上一次的涨跌：这才是「改完有没有变快」的直接答案
        if (pts.Count >= 2)
        {
            var prev = pts[^2].TokS;
            var d = pts[^1].TokS - prev;
            var pct = prev > 0 ? d / prev * 100 : 0;
            using var b = new SolidBrush(d >= 0 ? GreenC : RedC);
            g.DrawString($"最新 {pts[^1].TokS:N0} tok/s（较上次 {(d >= 0 ? "+" : "")}{d:N0} / {pct:N1}%）",
                SmallFont, b, padL + 4, 3);
        }

        var line = pts.Select((p, i) => new PointF((float)X(i), (float)Y(p.TokS))).ToArray();
        using (var pen = new Pen(GreenC, 1.8f)) g.DrawLines(pen, line);
        using (var dot = new SolidBrush(GreenC))
            foreach (var p in line) g.FillEllipse(dot, p.X - 2f, p.Y - 2f, 4, 4);
    }

    // ================= 日志 / 状态 / 线程 =================

    private bool IsInvalid
    {
        get { lock (_sessionGate) return _invalid; }
    }

    private string GetInvalidReason()
    {
        lock (_sessionGate) return _invalidReason;
    }

    /// <summary>主窗在引擎重启、停止或切换会话时调用。可重复调用；只有第一次会改写状态/日志。</summary>
    public void InvalidateRun(string reason)
    {
        var text = string.IsNullOrWhiteSpace(reason) ? "对应引擎会话已结束或切换。" : reason.Trim();
        lock (_sessionGate)
        {
            if (_invalid) return;
            _invalid = true;
            _invalidReason = text;
        }

        CancelActiveWork();
        UiThread.Post(this, ApplyInvalidRunUi);
    }

    private void ApplyInvalidRunUi()
    {
        lock (_sessionGate)
        {
            if (!_invalid || _invalidUiApplied) return;
            _invalidUiApplied = true;
        }
        if (IsDisposed) return;

        EndRunUi("", RedC);
        AppendLog("[失效] " + GetInvalidReason());
    }

    private bool CanStartRun(out string reason)
    {
        lock (_sessionGate)
        {
            if (_invalid)
            {
                reason = _invalidReason;
                return false;
            }
        }

        var currentRunId = _launch.CurrentRunId;
        if (currentRunId != RunId)
        {
            reason = $"当前引擎会话已切换（本窗 #{RunId}，当前 #{currentRunId}）";
            return false;
        }
        if (!_launch.IsRunning)
        {
            reason = $"引擎会话 #{RunId} 已停止";
            return false;
        }

        reason = "";
        return true;
    }

    private void ExplainCannotRun(string reason)
    {
        SetStatus((IsInvalid ? "本测速会话已失效：" : "无法开始测速：") + reason, RedC);
        AppendLog("[不可开始] " + reason);
    }

    private void CancelActiveWork()
    {
        CancellationTokenSource? ready;
        BenchmarkRunner? runner;
        lock (_sessionGate)
        {
            ready = _readyCts;
            runner = _runner;
        }

        try { ready?.Cancel(); }
        catch (ObjectDisposedException) { }
        runner?.Stop();
    }

    private void AppendLog(string line)
    {
        _log.SelectionStart = _log.TextLength;
        // AV-01：Core 不再返回 System.Drawing.Color，旧 UI 在这里做最小映射（RGB 数值未变）。
        var rgb = LogClassify.Classify(line);
        _log.SelectionColor = Color.FromArgb(rgb.R, rgb.G, rgb.B);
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

    private void SetStatus(string text, Color color)
    {
        _statusLbl.Text = text;
        _statusLbl.ForeColor = color;
    }

    /// <summary>后台 Task 回调切回 UI 线程。语义见 <see cref="UiThread.Post"/>。</summary>
    private void Ui(Action action) => UiThread.Post(this, action);

    /// <summary>主窗在引擎重启后重建测速窗前调用：跳过「还在跑」确认，直接停 Runner 并关窗。
    /// （后台 Task 的回调经 Ui() 检查 IsDisposed，关窗后自动成为 no-op，不会踩已释放控件。）</summary>
    public void CloseForRecreate()
    {
        _forceClose = true;
        CancelActiveWork();     // 还在等服务就绪时也要停
        Close();
    }

    private void OnFormClosing(object? s, FormClosingEventArgs e)
    {
        if (_forceClose) return;                 // 重建路径直接关（Runner 已在 CloseForRecreate 里 Stop）
        if (!_running) return;
        var r = MessageBox.Show(this, "测速还在跑，关闭窗口将停止它。继续？", "测速运行中",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (r != DialogResult.Yes) { e.Cancel = true; return; }
        CancelActiveWork();     // 等待服务就绪期间关窗：取消探活，async 续体见 IsDisposed 会直接退出
    }
}
