using System;
using System.Drawing;
using System.Windows.Forms;
using LlmLauncher.Core;

namespace LlmLauncher;

/// <summary>独立性能面板（点主窗「监控」进入）：电脑性能 + 引擎实时读数。
/// 纯代码建窗体（同 BenchForm / EnvDialog 先例，不另写 Designer 文件）。
/// 数据分两路，职责不混：
///   ① 硬件（CPU/内存/GPU/显存/温度/功耗）← SystemSampler 后台线程每秒采，UI 只读快照；
///   ② 引擎实时（tok/s、draft 命中）← 订阅 LauncherService.LogLine 喂 LiveGenParser。
///   ③ 存活时间 ← LauncherService.Uptime（启动时刻由服务自己记，面板不自己数秒）。
/// UI 侧只有一个 1s Timer 负责读快照 + 重画，绝不在 UI 线程做采样。</summary>
public sealed class MonitorForm : Form
{
    // 主题色（与 MainForm.Designer / BenchForm 一致）
    private static readonly Color FormBg  = Color.FromArgb(16, 19, 24);
    private static readonly Color Surface = Color.FromArgb(23, 27, 34);
    private static readonly Color Well    = Color.FromArgb(18, 21, 28);
    private static readonly Color BorderC = Color.FromArgb(42, 48, 59);
    private static readonly Color TextC   = Color.FromArgb(214, 219, 227);
    private static readonly Color DimC    = Color.FromArgb(139, 148, 163);
    private static readonly Color GreenC  = Color.FromArgb(63, 185, 80);
    private static readonly Color RedC    = Color.FromArgb(248, 81, 73);
    private static readonly Color CInfo   = Color.FromArgb(154, 164, 178);
    private static readonly Color CWarn   = Color.FromArgb(210, 153, 34);

    private static readonly Font UiFont    = new("Microsoft YaHei UI", 9F);
    private static readonly Font BoldFont  = new("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
    private static readonly Font SmallFont = new("Microsoft YaHei UI", 8F);
    private static readonly Font ValueFont = new("Consolas", 15F, FontStyle.Bold);

    private readonly LauncherService _launch;
    private readonly SystemSampler _sampler = new();
    private readonly LiveGenParser _live;
    private readonly object _liveGate = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };

    private readonly TileBox[] _tiles = new TileBox[12];
    private readonly Label _statusLbl;
    private readonly Label _subLbl;

    // 实时 tok/s 超过这个时长没更新就视为「已停下」：数字不该在生成结束后继续亮着
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(6);

    /// <summary>构造期回灌的历史日志行不算「实时」：它们直接喂进解析器，不经过 OnEngineLine。
    /// 只有真的收到一条**开窗之后**的日志，才说明引擎还在往外吐读数——否则刚打开面板就会把
    /// 一个早已结束的请求留下的 tok/s 显示成绿色实时值，自相矛盾。</summary>
    private volatile bool _liveSinceOpen;

    private const int T_CPU = 0, T_MEM = 1, T_CPUT = 2, T_CPUP = 3, T_GPUL = 4,
                      T_VRAM = 5, T_GPUT = 6, T_GPUP = 7, T_TPS = 8, T_PREFILL = 9,
                      T_DRAFT = 10, T_UP = 11;

    public MonitorForm(LauncherService launch, string modelFormat, string engineDisplay, string[] existingLog)
    {
        _launch = launch;
        _live = new LiveGenParser(modelFormat);

        // 窗体后开：先把引擎启动期的日志喂一遍（tok/s 行约每 3s 一条，错过就白等一个周期）
        foreach (var l in existingLog) _live.Feed(l);

        Text = $"性能监控 — {engineDisplay}";
        StartPosition = FormStartPosition.CenterParent;
        Font = UiFont;
        BackColor = FormBg;
        ForeColor = TextC;
        ClientSize = new Size(640, 600);
        MinimumSize = new Size(560, 560);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, BackColor = FormBg,
            ColumnCount = 2, RowCount = 8,
            Padding = new Padding(16, 16, 16, 8),
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
        for (var i = 0; i < 6; i++) root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F / 6F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26F));   // 状态行
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 20F));   // 副标题行

        Add(root, "CPU 占用", T_CPU, 0, 0);
        Add(root, "内存", T_MEM, 1, 0);
        Add(root, "CPU 温度", T_CPUT, 0, 1);
        Add(root, "CPU 功耗", T_CPUP, 1, 1);
        Add(root, "GPU 利用率", T_GPUL, 0, 2);
        Add(root, "显存", T_VRAM, 1, 2);
        Add(root, "GPU 温度", T_GPUT, 0, 3);
        Add(root, "GPU 功耗", T_GPUP, 1, 3);
        Add(root, "实时生成速度", T_TPS, 0, 4);
        Add(root, "prefill 速度", T_PREFILL, 1, 4);
        Add(root, "draft 命中", T_DRAFT, 0, 5);
        Add(root, "模型存活时间", T_UP, 1, 5);

        _statusLbl = new Label
        {
            Dock = DockStyle.Fill, ForeColor = DimC, Font = SmallFont,
            TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true,
        };
        _subLbl = new Label
        {
            Dock = DockStyle.Fill, ForeColor = DimC, Font = SmallFont,
            TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true,
        };
        root.Controls.Add(_statusLbl, 0, 6);
        root.SetColumnSpan(_statusLbl, 2);
        root.Controls.Add(_subLbl, 0, 7);
        root.SetColumnSpan(_subLbl, 2);

        Controls.Add(root);

        _launch.LogLine += OnEngineLine;
        _timer.Tick += (_, _) => Refresh_();
        FormClosed += (_, _) =>
        {
            _timer.Stop();
            _launch.LogLine -= OnEngineLine;
            _sampler.Dispose();
        };

        Refresh_();   // 首帧先画上（否则头一秒是空白）
        _timer.Start();
    }

    /// <summary>LogLine 在后台线程触发（见 LauncherService），只喂解析器，不碰控件。</summary>
    private void OnEngineLine(string line)
    {
        _liveSinceOpen = true;
        lock (_liveGate) _live.Feed(line);
    }

    private void Add(TableLayoutPanel root, string title, int index, int col, int row)
    {
        var tile = MakeTile(title);
        _tiles[index] = tile;
        root.Controls.Add(tile.Panel, col, row);
    }

    private static TileBox MakeTile(string title)
    {
        var p = new Panel { Dock = DockStyle.Fill, BackColor = Surface, Margin = new Padding(0, 0, 12, 10) };
        p.Paint += (_, e) =>
        {
            using var pen = new Pen(BorderC);
            e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
        };
        p.Controls.Add(new Label
        {
            Text = title, AutoSize = true, ForeColor = DimC, Font = BoldFont, Location = new Point(12, 6),
        });

        var v = new Label
        {
            Text = "—", AutoSize = false, ForeColor = TextC, Font = ValueFont,
            Location = new Point(12, 24), Height = 26,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            AutoEllipsis = true,
        };
        var bar = new Bar { Location = new Point(12, 52), Height = 6 };
        var note = new Label
        {
            Text = string.Empty, AutoSize = false, ForeColor = DimC, Font = SmallFont,
            Location = new Point(12, 60), Height = 14, TextAlign = ContentAlignment.MiddleRight,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
        };
        p.Controls.Add(v);
        p.Controls.Add(bar);
        p.Controls.Add(note);

        // 值/条/备注宽度随瓷砖伸缩：瓷砖尺寸在布局前是 0，只能在 SizeChanged 里补
        p.SizeChanged += (_, _) =>
        {
            var w = Math.Max(10, p.Width - 24);
            v.Width = w;
            bar.Width = w;
            note.Width = w;
        };
        return new TileBox(p, v, note, bar);
    }

    private void Refresh_()
    {
        var s = _sampler.Read();

        // ── CPU / 内存 ──
        SetValue(T_CPU, Pct(s.CpuLoadPct), s.CpuLoadPct is { } cl ? LoadColor(cl) : TextC);
        SetBar(T_CPU, s.CpuLoadPct is { } cl2 ? cl2 / 100.0 : null, LoadColor(s.CpuLoadPct ?? 0));
        SetNote(T_CPU, s.CpuLoadPct is { } cl3 ? $"空闲 {100 - cl3:F1} %" : string.Empty);

        var memUsed = s.MemUsedGb; var memTotal = s.MemTotalGb;
        var memFrac = memUsed is { } mu && memTotal is { } mt && mt > 0 ? mu / mt : (double?)null;
        SetValue(T_MEM, memUsed is { } u && memTotal is { } tot ? $"{u:F1} / {tot:F1} GB" : "—");
        SetBar(T_MEM, memFrac, LoadColor(memFrac is { } mf ? mf * 100 : 0));
        SetNote(T_MEM, memFrac is { } mf2 ? $"余 {memTotal!.Value - memUsed!.Value:F1} GB" : string.Empty);

        SetValue(T_CPUT, s.CpuTempC is { } ct ? $"{ct:F0} °C" : "—", s.CpuTempC is { } ct2 ? TempColor(ct2) : DimC);
        SetBar(T_CPUT, s.CpuTempC is { } ct3 ? ct3 / 100.0 : null, TempColor(s.CpuTempC ?? 0));
        SetNote(T_CPUT, string.Empty);

        SetValue(T_CPUP, s.CpuPowerW is { } cp ? $"{cp:F1} W" : "—", s.CpuPowerW is null ? DimC : TextC);
        SetBar(T_CPUP, null, GreenC);
        SetNote(T_CPUP, string.Empty);

        // ── GPU ──
        SetValue(T_GPUL, Pct(s.GpuLoadPct), s.GpuLoadPct is { } gl ? LoadColor(gl) : TextC);
        SetBar(T_GPUL, s.GpuLoadPct is { } gl2 ? gl2 / 100.0 : null, LoadColor(s.GpuLoadPct ?? 0));
        SetNote(T_GPUL, s.GpuLoadPct is { } gl3 ? $"空闲 {100 - gl3:F1} %" : string.Empty);

        var vramUsed = s.GpuMemUsedMib; var vramTotal = s.GpuMemTotalMib;
        var vramFrac = vramUsed is { } vu && vramTotal is { } vt && vt > 0 ? vu / vt : (double?)null;
        SetValue(T_VRAM, vramUsed is { } v1 && vramTotal is { } v2
            ? $"{v1 / 1024.0:F1} / {v2 / 1024.0:F1} GB" : "—");
        SetBar(T_VRAM, vramFrac, LoadColor(vramFrac is { } vf ? vf * 100 : 0));
        SetNote(T_VRAM, vramFrac is { } vf2
            ? $"余 {(vramTotal!.Value - vramUsed!.Value) / 1024.0:F1} GB" : string.Empty);

        SetValue(T_GPUT, s.GpuTempC is { } gt ? $"{gt:F0} °C" : "—", s.GpuTempC is { } gt2 ? TempColor(gt2) : DimC);
        SetBar(T_GPUT, s.GpuTempC is { } gt3 ? gt3 / 100.0 : null, TempColor(s.GpuTempC ?? 0));
        SetNote(T_GPUT, string.Empty);

        SetValue(T_GPUP, s.GpuPowerW is { } gp ? $"{gp:F1} W" : "—", s.GpuPowerW is null ? DimC : TextC);
        SetBar(T_GPUP, null, GreenC);
        SetNote(T_GPUP, string.Empty);

        // ── 模型存活时间（服务自己记启动时刻，面板只读）──
        if (_launch.Uptime is { } up)
        {
            SetValue(T_UP, Fmt(up), GreenC);
            SetNote(T_UP, _launch.StartedAt is { } st ? $"启动于 {st:HH:mm:ss}" : string.Empty);
        }
        else
        {
            SetValue(T_UP, "—", DimC);
            SetNote(T_UP, "服务未运行");
        }
        SetBar(T_UP, null, GreenC);

        // ── 引擎实时读数 ──
        double? tps; LiveGenParser.Freshness tpsFresh; DateTime tpsAt;
        double? prefill; LiveGenParser.Freshness pfFresh; DateTime pfAt; long? pfTok;
        double? draft; LiveGenParser.Freshness draftFresh; long? dAcc; long? dGen;
        lock (_liveGate)
        {
            tps = _live.TokSPerSec; tpsFresh = _live.TokSFreshness; tpsAt = _live.TokSAt;
            prefill = _live.PrefillTokSPerSec; pfFresh = _live.PrefillFreshness;
            pfAt = _live.PrefillAt; pfTok = _live.PrefillTokens;
            draft = _live.DraftPct; draftFresh = _live.DraftFreshness;
            dAcc = _live.DraftAccepted; dGen = _live.DraftGenerated;
        }

        // 生成停下后 tok/s 会一直停在最后一次读数上 —— 超过 StaleAfter 就灰掉，别冒充实时。
        // 服务已停则立刻撤下（不等 6s）：死进程的读数一分钟都不该留在屏幕上。
        // _liveSinceOpen 挡住「开窗前回灌的历史行」：那些行没经过 OnEngineLine。
        var stale = !_liveSinceOpen || !_launch.IsRunning || tpsFresh != LiveGenParser.Freshness.Live
                    || DateTime.Now - tpsAt > StaleAfter;
        if (tps is { } t && !stale)
        {
            SetValue(T_TPS, $"{t:F1} tok/s", GreenC);
        }
        else
        {
            SetValue(T_TPS, _launch.IsRunning ? "空闲" : "—", DimC);
        }
        SetBar(T_TPS, null, GreenC);
        SetNote(T_TPS, string.Empty);

        // prefill 速度：llama.cpp 只在请求结束给（LastRequest），NInfer 在 5s 窗口行给（Live）。
        // 「上一请求」这个限定词放小字行，不放数值行 —— 数值行宽度有限，加长会被省略号截掉。
        switch (pfFresh)
        {
            case LiveGenParser.Freshness.Live:
                // 与 tok/s 同一条判据：过期或服务已停就不算实时（服务停的那一刻就该撤，不必等 6s）。
                var pfStale = !_liveSinceOpen || !_launch.IsRunning || DateTime.Now - pfAt > StaleAfter;
                SetValue(T_PREFILL, pfStale ? (_launch.IsRunning ? "空闲" : "—") : prefill is { } p1 ? $"{p1:F1} tok/s" : "—",
                    pfStale ? DimC : GreenC);
                SetNote(T_PREFILL, pfTok is { } pt && !pfStale ? $"{pt:N0} tok" : string.Empty);
                break;
            case LiveGenParser.Freshness.LastRequest:
                // 「上一请求」的读数属于已经结束的那个请求，但进程可能已经不在了 ——
                // 服务停了还挂着上一条读数，就是把死进程的数据当现状展示。
                SetValue(T_PREFILL, !_launch.IsRunning ? "—"
                    : prefill is { } p2 ? $"{p2:F1} tok/s" : "—", CInfo);
                SetNote(T_PREFILL, _launch.IsRunning && pfTok is { } pt2 ? $"上一请求 · {pt2:N0} tok" : string.Empty);
                break;
            default:
                SetValue(T_PREFILL, _launch.IsRunning ? "空闲" : "—", DimC);
                SetNote(T_PREFILL, string.Empty);
                break;
        }
        SetBar(T_PREFILL, null, GreenC);

        switch (draftFresh)
        {
            case LiveGenParser.Freshness.Live:
                // 同 tok/s：开窗前回灌的历史行不算实时，只灰显数值不加绿；服务停了也撤下。
                SetValue(T_DRAFT, !_launch.IsRunning ? "—" : draft is { } d ? $"{d:F1} %" : "—",
                    _liveSinceOpen && _launch.IsRunning && draft is > 0 ? GreenC : DimC);
                SetNote(T_DRAFT, string.Empty);
                break;
            case LiveGenParser.Freshness.LastRequest:
                // NInfer 的实时行里没有 draft 字段，只能取请求结束行 —— 必须写明不是实时。
                // 同 prefill：服务停了就撤下，别把死进程的读数当现状；限定词放小字行，
                // 数值行加长会被 AutoEllipsis 截成「99.0 %（上一请...」。
                SetValue(T_DRAFT, !_launch.IsRunning ? "—"
                    : draft is { } d3 ? $"{d3:F1} %" : "—", CInfo);
                SetNote(T_DRAFT, _launch.IsRunning && dAcc is { } a && dGen is { } g
                    ? $"上一请求 · {a}/{g}" : string.Empty);
                break;
            default:
                SetValue(T_DRAFT, "—", DimC);
                SetNote(T_DRAFT, string.Empty);
                break;
        }
        SetBar(T_DRAFT, _launch.IsRunning && draft is { } dd && draftFresh != LiveGenParser.Freshness.None
            ? dd / 100.0 : null,
            draft is { } dd2 ? LoadColor(100 - dd2) : GreenC);

        // ── 底栏 ──
        _statusLbl.Text = s.Error is { } err ? "⚠ " + err
            : s.Available ? string.Empty
            : "硬件监控未就绪…";
        _statusLbl.ForeColor = s.Error != null ? CWarn : DimC;

        // 读不到 CPU 温度/功耗时补一句为什么 —— 这条以前写成「非管理员才读不到」，是错的：
        // 真正的门是 PawnIO 驱动通道（LHM ≥0.9.6 才打得开 PawnIO 2.x 设备），且仍需管理员权限。
        var hint = s.CpuTempC == null && s.CpuPowerW == null
            ? " · CPU 温度/功耗需以管理员运行（依赖 PawnIO 驱动）"
            : string.Empty;
        _subLbl.Text = (s.GpuName is { } gn ? gn : "未检测到 GPU") + hint;
    }

    /// <summary>占用率配色：越高越红。温度同理，按 70/85 两档。</summary>
    private static Color LoadColor(double pct) => pct >= 90 ? RedC : pct >= 70 ? CWarn : GreenC;
    private static Color TempColor(double c) => c >= 85 ? RedC : c >= 70 ? CWarn : GreenC;

    /// <summary>存活时长：过一天带上天数，否则 hh:mm:ss。</summary>
    private static string Fmt(TimeSpan t) => t.TotalDays >= 1
        ? $"{(int)t.TotalDays}天 {t.Hours:D2}:{t.Minutes:D2}:{t.Seconds:D2}"
        : $"{t.Hours:D2}:{t.Minutes:D2}:{t.Seconds:D2}";

    private void SetValue(int index, string text, Color? color = null)
    {
        var l = _tiles[index].Value;
        if (l.Text != text) l.Text = text;
        l.ForeColor = color ?? TextC;
    }

    private void SetBar(int index, double? fraction, Color fill) => _tiles[index].Bar.Set(fraction, fill);

    private void SetNote(int index, string text)
    {
        var l = _tiles[index].Note;
        if (l.Text != text) l.Text = text;
    }

    private static string Pct(double? v) => v is { } x ? $"{x:F1} %" : "—";

    /// <summary>瓷砖 = 标题 + 数值 + 细进度条 + 右侧小字（余量/说明）。</summary>
    private sealed class TileBox(Panel panel, Label value, Label note, Bar bar)
    {
        public Panel Panel { get; } = panel;
        public Label Value { get; } = value;
        public Label Note { get; } = note;
        public Bar Bar { get; } = bar;
    }

    /// <summary>细进度条：Fraction=null（读不到）时只留槽底不画填充，避免把「没有数据」画成「0% 占用」。</summary>
    private sealed class Bar : Panel
    {
        private double? _fraction;
        private Color _fill = GreenC;

        public Bar()
        {
            BackColor = Well;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                     | ControlStyles.OptimizedDoubleBuffer, true);
        }

        public void Set(double? fraction, Color fill)
        {
            _fraction = fraction;
            _fill = fill;
            // 没有比例的项（功耗/速度/存活时间没有天然上限）干脆不画条：
            // 留一根空槽会被读成「0%」，比不显示更误导。
            Visible = fraction != null;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Well);
            if (_fraction is { } f)
            {
                var w = (int)Math.Round(Math.Clamp(f, 0.0, 1.0) * Width);
                if (w > 0)
                {
                    using var b = new SolidBrush(_fill);
                    e.Graphics.FillRectangle(b, 0, 0, w, Height);
                }
            }
        }
    }
}
