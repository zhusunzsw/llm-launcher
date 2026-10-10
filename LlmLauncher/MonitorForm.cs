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
/// UI 侧只有一个 1s Timer 负责读快照 + 重画，绝不在 UI 线程做采样。</summary>
public sealed class MonitorForm : Form
{
    // 主题色（与 MainForm.Designer / BenchForm 一致）
    private static readonly Color FormBg  = Color.FromArgb(16, 19, 24);
    private static readonly Color Surface = Color.FromArgb(23, 27, 34);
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
    private readonly string _engineDisplay;
    private readonly SystemSampler _sampler = new();
    private readonly LiveGenParser _live;
    private readonly object _liveGate = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };

    private readonly Label[] _values = new Label[8];
    private readonly Label _statusLbl;
    private readonly Label _subLbl;

    // 实时 tok/s 超过这个时长没更新就视为「已停下」：数字不该在生成结束后继续亮着
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(6);

    /// <summary>构造期回灌的历史日志行不算「实时」：它们直接喂进解析器，不经过 OnEngineLine。
    /// 只有真的收到一条**开窗之后**的日志，才说明引擎还在往外吐读数——否则刚打开面板就会把
    /// 一个早已结束的请求留下的 tok/s 显示成绿色实时值，自相矛盾。</summary>
    private volatile bool _liveSinceOpen;

    private const int T_CPU = 0, T_MEM = 1, T_GPUL = 2, T_VRAM = 3, T_GPUT = 4, T_GPUP = 5, T_TPS = 6, T_DRAFT = 7;

    public MonitorForm(LauncherService launch, string modelFormat, string engineDisplay, string[] existingLog)
    {
        _launch = launch;
        _engineDisplay = engineDisplay;
        _live = new LiveGenParser(modelFormat);

        // 窗体后开：先把引擎启动期的日志喂一遍（tok/s 行约每 3s 一条，错过就白等一个周期）
        foreach (var l in existingLog) _live.Feed(l);

        Text = $"性能监控 — {engineDisplay}";
        StartPosition = FormStartPosition.CenterParent;
        Font = UiFont;
        BackColor = FormBg;
        ForeColor = TextC;
        ClientSize = new Size(600, 460);
        MinimumSize = new Size(520, 400);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, BackColor = FormBg,
            ColumnCount = 2, RowCount = 6,
            Padding = new Padding(16, 16, 16, 8),
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
        for (var i = 0; i < 4; i++) root.RowStyles.Add(new RowStyle(SizeType.Percent, 25F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26F));   // 状态行
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 20F));   // 副标题行

        root.Controls.Add(Tile("CPU 占用", T_CPU), 0, 0);
        root.Controls.Add(Tile("内存", T_MEM), 1, 0);
        root.Controls.Add(Tile("GPU 利用率", T_GPUL), 0, 1);
        root.Controls.Add(Tile("显存", T_VRAM), 1, 1);
        root.Controls.Add(Tile("GPU 温度", T_GPUT), 0, 2);
        root.Controls.Add(Tile("GPU 功耗", T_GPUP), 1, 2);
        root.Controls.Add(Tile("实时生成速度", T_TPS), 0, 3);
        root.Controls.Add(Tile("draft 命中", T_DRAFT), 1, 3);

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
        root.Controls.Add(_statusLbl, 0, 4);
        root.SetColumnSpan(_statusLbl, 2);
        root.Controls.Add(_subLbl, 0, 5);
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

    private Panel Tile(string title, int index)
    {
        var p = new Panel { Dock = DockStyle.Fill, BackColor = Surface, Margin = new Padding(0, 0, 12, 12) };
        p.Paint += (_, e) =>
        {
            using var pen = new Pen(BorderC);
            e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
        };
        p.Controls.Add(new Label
        {
            Text = title, AutoSize = true, ForeColor = DimC, Font = BoldFont, Location = new Point(12, 8),
        });
        var v = new Label
        {
            Text = "—", AutoSize = false, ForeColor = TextC, Font = ValueFont,
            Location = new Point(12, 30), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            AutoEllipsis = true,
        };
        p.Controls.Add(v);
        // 值标签宽度随瓷砖伸缩：瓷砖尺寸在布局前是 0，只能在 SizeChanged 里补
        p.SizeChanged += (_, _) => v.Width = Math.Max(10, p.Width - 24);
        _values[index] = v;
        return p;
    }

    private void Refresh_()
    {
        var s = _sampler.Read();

        Set(T_CPU, Pct(s.CpuLoadPct));
        Set(T_MEM, s.MemUsedGb is { } mu && s.MemTotalGb is { } mt
            ? $"{mu:F1} / {mt:F1} GB"
            : "—");
        Set(T_GPUL, Pct(s.GpuLoadPct));
        Set(T_VRAM, s.GpuMemUsedMib is { } vu && s.GpuMemTotalMib is { } vt
            ? $"{vu / 1024.0:F1} / {vt / 1024.0:F1} GB"
            : "—");
        Set(T_GPUT, s.GpuTempC is { } gt ? $"{gt:F0} °C" : "—");
        Set(T_GPUP, s.GpuPowerW is { } gp ? $"{gp:F1} W" : "—");

        // ── 引擎实时读数 ──
        double? tps; LiveGenParser.Freshness tpsFresh; DateTime tpsAt;
        double? draft; LiveGenParser.Freshness draftFresh; long? dAcc; long? dGen;
        lock (_liveGate)
        {
            tps = _live.TokSPerSec; tpsFresh = _live.TokSFreshness; tpsAt = _live.TokSAt;
            draft = _live.DraftPct; draftFresh = _live.DraftFreshness;
            dAcc = _live.DraftAccepted; dGen = _live.DraftGenerated;
        }

        // 生成停下后 tok/s 会一直停在最后一次读数上 —— 超过 StaleAfter 就灰掉，别冒充实时。
        // _liveSinceOpen 挡住「开窗前回灌的历史行」：那些行没经过 OnEngineLine。
        var stale = !_liveSinceOpen || tpsFresh != LiveGenParser.Freshness.Live
                    || DateTime.Now - tpsAt > StaleAfter;
        if (tps is { } t && !stale)
        {
            Set(T_TPS, $"{t:F1} tok/s", GreenC);
        }
        else
        {
            Set(T_TPS, _launch.IsRunning ? "空闲" : "—", DimC);
        }

        switch (draftFresh)
        {
            case LiveGenParser.Freshness.Live:
                // 同 tok/s：开窗前回灌的历史行不算实时，只灰显数值不加绿
                Set(T_DRAFT, draft is { } d ? $"{d:F1} %" : "—",
                    _liveSinceOpen && draft is { } d2 && d2 > 0 ? GreenC : DimC);
                break;
            case LiveGenParser.Freshness.LastRequest:
                // NInfer 的实时行里没有 draft 字段，只能取请求结束行 —— 必须写明不是实时
                Set(T_DRAFT, draft is { } d3 ? $"{d3:F1} %（上一请求 {dAcc}/{dGen}）" : "—", CInfo);
                break;
            default:
                Set(T_DRAFT, "—", DimC);
                break;
        }

        _statusLbl.Text = s.Error is { } err ? "⚠ " + err
            : s.Available ? string.Empty
            : "硬件监控未就绪…";
        _statusLbl.ForeColor = s.Error != null ? CWarn : DimC;

        _subLbl.Text = (s.GpuName is { } gn ? gn : "未检测到 GPU")
            + " · 非管理员运行时 CPU 温度/功耗读不到，故不显示该项";
    }

    private void Set(int index, string text, Color? color = null)
    {
        var l = _values[index];
        if (l.Text != text) l.Text = text;
        l.ForeColor = color ?? TextC;
    }

    private static string Pct(double? v) => v is { } x ? $"{x:F1} %" : "—";
}
