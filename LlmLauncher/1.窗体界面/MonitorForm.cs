using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using LlmLauncher.Core;

namespace LlmLauncher;

/// <summary>独立性能面板（点主窗「监控」进入）：电脑性能 + 引擎实时读数。
/// 界面（配色/字体/瓷砖工厂/自绘进度条与迷你曲线/布局）全在 MonitorForm.Designer.cs，本文件只管功能。
/// 数据分三路，职责不混：
///   ① 硬件（CPU/内存/GPU/显存/温度/功耗/磁盘吞吐/PCIe 吞吐）← SystemSampler 后台线程每秒采，UI 只读快照；
///   ② 引擎实时（tok/s、draft 命中）← 订阅 LauncherService.LogLine 喂 LiveGenParser；
///   ③ 引擎自报（模型状态/加载进度/上下文占用/专家缓存/功耗上限/PCIe 代数宽度）← EngineMetrics 每秒 GET /metrics，
///      strata 家族与 Basalt 有这个端点；其余引擎整路不可用、对应瓷砖显「—」。
///   磁盘/PCIe 速率两条路都有：本地采样优先，缺了才回退 ③（引擎自己的 psutil / NVML 口径）。
///   ④ 存活时间 ← LauncherService.Uptime（启动时刻由服务自己记，面板不自己数秒）。
/// UI 侧只有一个 1s Timer 负责读快照 + 攒曲线历史 + 重画，绝不在 UI 线程做采样。</summary>
public sealed partial class MonitorForm : Form
{
    private readonly LauncherService _launch;
    private readonly SystemSampler _sampler = new();
    private LiveGenParser _live;
    private readonly object _liveGate = new();

    private EngineMetrics? _engine;
    private (long RunId, string Host, int Port, string? ApiKey)? _engineTarget;
    private ActiveRun? _activeRun;
    private long _liveRunId;

    /// <summary>开窗以来各瓷砖的最大值（下标同瓷砖）。瞬时值答不了「这一轮显存/温度峰值冲到多少」，
    /// 而小字行本来就空着 —— 用它填，不再加格子。</summary>
    private readonly double?[] _peak = new double?[16];

    /// <summary>窗口位置/大小/置顶存这（跨重启记住），AppRoot 是 ui-state.json 所在目录。</summary>
    private readonly UiState _ui;
    private readonly string _appRoot;

    // 实时 tok/s 超过这个时长没更新就视为「已停下」：数字不该在生成结束后继续亮着
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(6);

    /// <summary>构造期回灌的历史日志行不算「实时」：它们直接喂进解析器，不经过 OnEngineLine。
    /// 只有真的收到一条**开窗之后**的日志，才说明引擎还在往外吐读数——否则刚打开面板就会把
    /// 一个早已结束的请求留下的 tok/s 显示成绿色实时值，自相矛盾。</summary>
    private volatile bool _liveSinceOpen;

    public MonitorForm(LauncherService launch, string[] existingLog, UiState ui, string appRoot)
    {
        _launch = launch;
        _ui = ui;
        _appRoot = appRoot;
        var run = _launch.CurrentRun;
        _activeRun = run;
        _liveRunId = run?.RunId ?? 0;
        _live = new LiveGenParser(run?.Plan?.IsLlamaFamily ?? true);

        // 先订阅再回灌，并用同一把锁挡住回灌期间的新日志；回灌结束后按到达顺序继续消费。
        lock (_liveGate)
        {
            _launch.LogLine += OnEngineLine;
            foreach (var l in existingLog) _live.Feed(l);
        }

        InitializeComponent();

        UpdateRunTitle(run);

        _launch.RunChanged += OnRunChanged;
        _timer.Tick += (_, _) => Refresh_();

        // 置顶与窗口几何：监控窗是「开着看」的常驻面板，每次弹回中央、被别的窗口盖住都很烦。
        // 右键菜单给两个开关；几何与置顶存进 ui-state.json（改过分辨率/拔了副屏就退回居中）。
        _topItem.CheckedChanged += (_, _) => TopMost = _topItem.Checked;
        _topItem.Checked = TopMost = _ui.MonitorTopMost;
        _resetItem.Click += (_, _) => ResetBounds();
        // 峰值只在开窗时累积，原先唯一的清零办法是关掉重开。换一个模型想单独看这一轮的
        // 温度/显存峰值（决定下一轮会不会 OOM）时，清一次比关窗重来顺手。
        _peaksItem.Click += (_, _) => { Array.Clear(_peak, 0, _peak.Length); Refresh_(); };
        RestoreBoundsFromState();

        FormClosed += (_, _) =>
        {
            _timer.Stop();
            _launch.LogLine -= OnEngineLine;
            _launch.RunChanged -= OnRunChanged;
            _sampler.Dispose();
            _engine?.Dispose();
            SaveWindowState();
        };

        Refresh_();   // 首帧先画上（否则头一秒是空白）
        _timer.Start();
    }

    /// <summary>LogLine 在后台线程触发（见 LauncherService），只喂解析器，不碰控件。</summary>
    private void OnEngineLine(long runId, string line)
    {
        var run = _launch.CurrentRun;
        if (run == null || run.RunId != runId) return;
        lock (_liveGate)
        {
            if (_launch.CurrentRun?.RunId != runId) return;
            if (runId < _liveRunId) return;
            if (runId > _liveRunId)
            {
                _liveRunId = runId;
                _live = new LiveGenParser(run.Plan?.IsLlamaFamily ?? true);
                _liveSinceOpen = false;
            }
            _live.Feed(line);
            _liveSinceOpen = true;
        }
    }

    private void OnRunChanged(ActiveRun _) => Ui(ApplyLatestRun);

    private void ApplyLatestRun()
    {
        if (!IsDisposed) ApplyRun(_launch.CurrentRun);
    }

    private void ApplyRun(ActiveRun? run)
    {
        if (IsDisposed) return;
        var switched = _activeRun?.RunId != run?.RunId;
        lock (_liveGate)
        {
            if (_liveRunId != (run?.RunId ?? 0))
            {
                _liveRunId = run?.RunId ?? 0;
                _live = new LiveGenParser(run?.Plan?.IsLlamaFamily ?? true);
                _liveSinceOpen = false;
            }
        }

        _activeRun = run;
        if (switched)
        {
            DisposeMetricsAsync(_engine);
            _engine = null;
            _engineTarget = null;
            Array.Clear(_peak, 0, _peak.Length);
            foreach (var history in _hist) history.Clear();
        }
        UpdateRunTitle(run);
        Refresh_();
    }

    private void UpdateRunTitle(ActiveRun? run) =>
        Text = run?.Plan is { } plan ? $"性能监控 — {plan.EngineDisplay}" : "性能监控";

    /// <summary>端点变了才重建轮询线程：否则每秒 Dispose+new 一个线程。</summary>
    private EngineMetrics? Engine(ActiveRun? run)
    {
        var live = run?.State is RunState.Starting or RunState.Running or RunState.Stopping;
        var target = live && run?.Plan?.Endpoint is { } endpoint
            ? (run.RunId, endpoint.Host, endpoint.Port, run.Plan.ApiKey)
            : ((long RunId, string Host, int Port, string? ApiKey)?)null;
        if (target != _engineTarget)
        {
            DisposeMetricsAsync(_engine);
            _engine = target is { } t ? new EngineMetrics(t.Host, t.Port, t.ApiKey) : null;
            _engineTarget = target;
        }
        return _engine;
    }

    private void Refresh_()
    {
        var s = _sampler.Read();
        var run = _activeRun;
        var isLive = run?.State is RunState.Starting or RunState.Running or RunState.Stopping;
        var e = Engine(run)?.Read() ?? EngineMetrics.Snapshot.None;

        // ── 模型状态（跨列）：状态 + 阶段文字 + 进度条 ──
        // 进度条口径：加载用 Basalt 的 live.load.percent（0..99）；读提示词用 prompt_read/prompt_total，
        // 生成时用 generated/max_tokens。Basalt 的 /metrics 没有后几项，缺的从日志行兜底
        // （LiveGenParser 的 pp= / tg= / loading 行），且只在同一状态下取 —— 免得上一请求的旧数留在屏上。
        double? liveLoadPct, liveLoadGib, liveGen, liveHit;
        long? liveRead, liveReadTotal;
        lock (_liveGate)
        {
            liveLoadPct = _live.LoadPercent; liveLoadGib = _live.LoadGib;
            liveRead = _live.PromptRead; liveReadTotal = _live.PromptTotal;
            liveGen = _live.Generated; liveHit = _live.ExpertCacheHitPct;
        }

        var loadPct = e.LoadPercent ?? (e.State == "loading" ? liveLoadPct : null);
        var loadGib = e.LoadGib ?? (e.State == "loading" ? liveLoadGib : null);
        var read = e.PromptRead ?? liveRead;
        var readTotal = e.PromptTotal ?? liveReadTotal;
        var gen = e.Generated ?? liveGen;

        double? progress = null;
        string phase = string.Empty;
        if (e.State == "loading" && (loadPct is not null || loadGib is not null))
        {
            if (loadPct is { } lp) progress = lp / 100.0;
            phase = loadGib is { } lg ? $"{lg:F1} GiB" : string.Empty;
        }
        else if (e.State == "reading" && read is { } pr && readTotal is { } pt && pt > 0)
        {
            progress = pr / (double)pt;
            phase = $"{pr:N0} / {pt:N0} tokens";
        }
        else if (gen is { } g)
        {
            // 有 max_tokens 才画进度；Basalt 的 live 没有这个字段 → 只报「已生成 N tokens」，
            // 不能拿别的数当分母，画一条没有意义的进度。
            if (e.MaxTokens is { } mx && mx > 0)
            {
                progress = g / (double)mx;
                phase = $"{g:N0} / {mx:N0} tokens";
            }
            else if (e.State is "generating" or "reading")
            {
                phase = $"已生成 {g:N0} tokens";
            }
        }

        var stateText = e.State switch
        {
            "loading"    => "加载中",
            "reading"    => "读取提示词",
            "generating" => "生成中",
            "idle"       => "空闲",
            "unloaded"   => "未载入",
            "asleep"     => "休眠",
            _            => null,
        };
        var runStateText = run?.State switch
        {
            RunState.Starting => "正在启动",
            RunState.Stopping => "正在停止",
            RunState.Stopped => "已停止",
            RunState.Failed => "运行失败",
            _ => null,
        };
        var stopFailed = run?.State == RunState.Running && !string.IsNullOrEmpty(run.Error);
        var shownState = stopFailed ? "运行中 · 停止失败"
                       : stateText ?? runStateText ?? (e.Available ? "—" : "无引擎读数");
        SetValue(T_STATE, shownState,
            stateText is "generating" or "reading" or "loading" ? GreenC
            : run?.State == RunState.Failed || stopFailed ? RedC
            : stateText != null || runStateText != null ? TextC : DimC);
        // 进度存在时才报百分比；加载早期可能只有 GiB、还没有 percent，不能留一个孤零零的「 · 44 %」。
        SetNote(T_STATE, progress is { } pg
            ? Append(phase, $"{pg * 100:F0} %") + (e.Phase is { } ph ? $" · {ph}" : string.Empty)
            : run?.Error is { } error ? error
            : Append(phase, e.Phase ?? string.Empty));
        SetBar(T_STATE, progress, GreenC, T_STATE, progress * 100, 100);

        // ── CPU / 内存 ──
        SetValue(T_CPU, Pct(s.CpuLoadPct), s.CpuLoadPct is { } cl ? LoadColor(cl) : TextC);
        SetBar(T_CPU, s.CpuLoadPct is { } cl2 ? cl2 / 100.0 : null, LoadColor(s.CpuLoadPct ?? 0),
            T_CPU, s.CpuLoadPct, 100);
        // 占用率不再报「空闲 X %」补数（用户 2026-10-17：没必要，占位一律用 —）
        SetNote(T_CPU, "—");

        var memUsed = s.MemUsedGb; var memTotal = s.MemTotalGb;
        var memFrac = memUsed is { } mu && memTotal is { } mt && mt > 0 ? mu / mt : (double?)null;
        // 有进度条的格子，数值色 = 条色：原先这两个格子画红条却配白字（「该信哪个」），
        // 深色界面里颜色是唯一的告警通道，不该在这里断掉。读不到时退回 DimC 的「—」。
        SetValue(T_MEM, memUsed is { } u && memTotal is { } tot ? $"{u:F1} / {tot:F1} GB" : "—",
            memFrac is { } mfc ? LoadColor(mfc * 100) : DimC);
        SetBar(T_MEM, memFrac, LoadColor(memFrac is { } mf ? mf * 100 : 0),
            T_MEM, memFrac * 100, 100);
        // 「余」优先用 LHM 的 Memory Available（Windows 的可用内存，含 standby），拿不到才相减。
        var memFree = s.MemAvailGb
                   ?? (memTotal is { } mt2 && memUsed is { } mu2 ? mt2 - mu2 : (double?)null);
        SetNote(T_MEM, memFree is { } mf2 ? $"余 {mf2:F1} GB" : string.Empty);

        SetValue(T_CPUT, s.CpuTempC is { } ct ? $"{ct:F0} °C" : "—", s.CpuTempC is { } ct2 ? TempColor(ct2) : DimC);
        SetBar(T_CPUT, s.CpuTempC is { } ct3 ? ct3 / 100.0 : null, TempColor(s.CpuTempC ?? 0), T_CPUT, s.CpuTempC, 100);
        // 空态归因（UI 评审 S4）：读不到也给一句为什么，不让整格只留一个「—」。
        // 措辞沿用底栏那句（真正的门是 PawnIO 驱动通道，且仍需管理员）。
        SetNote(T_CPUT, Peak(T_CPUT, s.CpuTempC) is { } ctp ? $"峰值 {ctp:F0} °C" : "需管理员");

        // 功耗：有了引擎自报的上限就按上限画占比，否则不画条（没有天然上限时一根满格条毫无意义）。
        SetValue(T_CPUP, s.CpuPowerW is { } cp ? $"{cp:F1} W" : "—", s.CpuPowerW is null ? DimC : TextC);
        SetBar(T_CPUP, null, GreenC, T_CPUP, s.CpuPowerW, null);
        SetNote(T_CPUP, s.CpuPowerW is null ? "需管理员" : string.Empty);

        // ── GPU ──
        SetValue(T_GPUL, Pct(s.GpuLoadPct), s.GpuLoadPct is { } gl ? LoadColor(gl) : TextC);
        SetBar(T_GPUL, s.GpuLoadPct is { } gl2 ? gl2 / 100.0 : null, LoadColor(s.GpuLoadPct ?? 0),
            T_GPUL, s.GpuLoadPct, 100);
        SetNote(T_GPUL, "—");

        var vramUsed = s.GpuMemUsedMib; var vramTotal = s.GpuMemTotalMib;
        var vramFrac = vramUsed is { } vu && vramTotal is { } vt && vt > 0 ? vu / vt : (double?)null;
        SetValue(T_VRAM, vramUsed is { } v1 && vramTotal is { } v2
            ? $"{v1 / 1024.0:F1} / {v2 / 1024.0:F1} GB" : "—",
            vramFrac is { } vfc ? LoadColor(vfc * 100) : DimC);
        SetBar(T_VRAM, vramFrac, LoadColor(vramFrac is { } vf ? vf * 100 : 0),
            T_VRAM, vramFrac * 100, 100);
        // 专家缓存/专家槽是「显存里装了什么」的唯一解释，有就替掉「余量」那行。
        // strata 只有缓存 MiB；Basalt 给 slots（每卡现有）与 expert_total（全模型），外加落盘量与专家缓存命中率。
        string vramNote;
        if (e.ExpertCacheMib is { } ecm)
        {
            vramNote = e.ExpertSlots is { } es
                ? $"{es:N0} slots · {ecm / 1024.0:F1} GB"
                : $"专家缓存 {ecm / 1024.0:F1} GB";
        }
        else if (e.ExpertSlots is { } es2)
        {
            vramNote = e.ExpertTotal is { } et ? $"{es2:N0}/{et:N0} slots" : $"{es2:N0} slots";
        }
        else
        {
            vramNote = vramFrac is { } vf2 ? $"余 {(vramTotal!.Value - vramUsed!.Value) / 1024.0:F1} GB" : string.Empty;
        }
        if (e.SpillMib is { } spill) vramNote = Append(vramNote, $"落盘 {spill / 1024.0:F1} GB");
        if (liveHit is { } hit) vramNote = Append(vramNote, $"命中 {hit:F0} %");
        SetNote(T_VRAM, Peak(T_VRAM, s.GpuMemUsedMib) is { } vpk
            ? Append(vramNote, $"峰 {vpk / 1024.0:F1} GB") : vramNote);

        SetValue(T_GPUT, s.GpuTempC is { } gt ? $"{gt:F0} °C" : "—", s.GpuTempC is { } gt2 ? TempColor(gt2) : DimC);
        SetBar(T_GPUT, s.GpuTempC is { } gt3 ? gt3 / 100.0 : null, TempColor(s.GpuTempC ?? 0), T_GPUT, s.GpuTempC, 100);
        SetNote(T_GPUT, Peak(T_GPUT, s.GpuTempC) is { } gtp ? $"峰值 {gtp:F0} °C" : string.Empty);

        // GPU 功耗：上限（如 180 W）来自引擎自报，LHM 不暴露 → 非 strata 仍只有裸数字、无条。
        // 读数优先 LHM；LHM 读不到时用引擎自报的每卡功耗（Basalt 的 hardware.gpus[0].power）。
        var gpuPower = s.GpuPowerW ?? e.GpuPowerW;
        var gpLimit = e.GpuPowerLimitW;
        SetValue(T_GPUP, gpuPower is { } gp ? $"{gp:F1} W" : "—", gpuPower is null ? DimC : TextC);
        SetBar(T_GPUP, gpuPower is { } gp2 && gpLimit is { } lim2 && lim2 > 0 ? gp2 / lim2 : null,
            gpLimit is { } lim3 ? LoadColor((gpuPower ?? 0) / lim3 * 100) : GreenC,
            T_GPUP, gpuPower, gpLimit);
        SetNote(T_GPUP, Append(Append(gpLimit is { } l ? $"上限 {l:F0} W" : string.Empty,
                Peak(T_GPUP, gpuPower) is { } gpp ? $"峰 {gpp:F0} W" : string.Empty),
            s.GpuPowerW is null && e.GpuPowerW is not null ? "引擎自报" : string.Empty));

        // 磁盘：读写是平级的两个数，并排放在同一个粗体读数里，小字只标哪边是哪边 ——
        // 不把「写」降级成小号灰字旁注（用户 2026-10-17：读写平级、都加粗）。
        // 数据源：本机 LHM 的 Storage 吞吐优先（所有引擎、引擎没起时也有），取不到才回退引擎自报
        // （strata 的 psutil 差值；非管理员时 LHM 枚举不到盘，正是靠这条兜底）。
        double? dr = s.DiskReadMbs ?? e.DiskReadMbs, dw = s.DiskWriteMbs ?? e.DiskWriteMbs;
        SetValue(T_DISK,
            dr is { } r && dw is { } w ? $"{r:F1} / {w:F1} MB/s"
                : dr is { } r2 ? $"{r2:F1} MB/s"
                : dw is { } w2 ? $"{w2:F1} MB/s" : "—",
            dr is null && dw is null ? DimC : TextC);
        SetBar(T_DISK, null, GreenC, T_DISK, dr, null);
        SetNote(T_DISK, dr is not null && dw is not null ? "读 / 写"
            : dr is not null ? "读" : dw is not null ? "写" : "需管理员");   // 非管理员时 LHM 枚举不到盘（S4 空态归因）

        // ── 模型存活时间（服务自己记启动时刻，面板只读）──
        var uptime = run is { StartedAt: { } started } &&
                     run.State is RunState.Running or RunState.Stopping
            ? DateTime.Now - started
            : (TimeSpan?)null;
        if (uptime is { } up)
        {
            SetValue(T_UP, Fmt(up), GreenC);
            SetNote(T_UP, run?.StartedAt is { } st ? $"启动于 {st:HH:mm:ss}" : string.Empty);
        }
        else
        {
            SetValue(T_UP, "—", DimC);
            SetNote(T_UP, run?.State switch
            {
                RunState.Starting => "启动中",
                RunState.Stopped => "服务已停止",
                RunState.Failed => "服务启动/运行失败",
                _ => "服务未运行",
            });
        }
        SetBar(T_UP, null, GreenC);

        // ── 引擎实时读数 ──
        double? tps; LiveGenParser.Freshness tpsFresh; DateTime tpsAt;
        double? prefill; LiveGenParser.Freshness pfFresh; DateTime pfAt; long? pfTok; double? ttft;
        double? draft; LiveGenParser.Freshness draftFresh; long? dAcc; long? dGen;
        lock (_liveGate)
        {
            tps = _live.TokSPerSec; tpsFresh = _live.TokSFreshness; tpsAt = _live.TokSAt;
            prefill = _live.PrefillTokSPerSec; pfFresh = _live.PrefillFreshness;
            pfAt = _live.PrefillAt; pfTok = _live.PrefillTokens; ttft = _live.PrefillMs;
            draft = _live.DraftPct; draftFresh = _live.DraftFreshness;
            dAcc = _live.DraftAccepted; dGen = _live.DraftGenerated;
        }

        // 生成停下后 tok/s 会一直停在最后一次读数上 —— 超过 StaleAfter 就灰掉，别冒充实时。
        // 服务已停则立刻撤下（不等 6s）：死进程的读数一分钟都不该留在屏幕上。
        // _liveSinceOpen 挡住「开窗前回灌的历史行」：那些行没经过 OnEngineLine。
        var stale = !_liveSinceOpen || !isLive || tpsFresh != LiveGenParser.Freshness.Live
                    || DateTime.Now - tpsAt > StaleAfter;
        // strata 的日志行不进 LiveGenParser，所以「解析器没有 + 引擎自报有」时用引擎那份，
        // 并在小字行标明来源 —— 两个来源混着显示而不说，就没法判断该信哪个。
        var engineTps = isLive && e.State == "generating" ? e.TokSPerSec : null;
        if (tps is { } t && !stale)
        {
            SetValue(T_TPS, $"{t:F1} tok/s", GreenC);
            // 小字行填**本窗峰值**：一是「这一轮最快多少」本来就要看，二是它正是下方那条
            // 自适应曲线的刻度上限 —— 曲线不标刻度，「看形状」看不出到底是 30 还是 70。
            SetNote(T_TPS, Peak(T_TPS, t) is { } pk ? $"峰 {pk:F1} tok/s" : string.Empty);
        }
        else if (engineTps is { } et)
        {
            SetValue(T_TPS, $"{et:F1} tok/s", GreenC);
            SetNote(T_TPS, "引擎自报");
        }
        else if (tps is { } last)
        {
            // 停下不清数：灰显 + 「上次」。生成一结束就把刚测出来的 tok/s 抹成「空闲」等于白测一趟，
            // strata 的面板也是把最后一次读数留在界面上。
            SetValue(T_TPS, $"{last:F1} tok/s", DimC);
            SetNote(T_TPS, "上次");
        }
        else
        {
            SetValue(T_TPS, "—", DimC);
            // 空态归因（UI 评审 S4）：这一格原先只有一个「—」，看不出是「服务没开」还是「开了但还没生成过」。
            SetNote(T_TPS, isLive ? "还没生成过" : "服务未运行");
        }
        // 曲线不跟着文字保留：停下喂 0 —— 时间轴继续走、线落到基线，而不是断开留白；
        // 从没读到过才留 null（断点），否则会平白画出一条「一直是 0」的假线。
        SetBar(T_TPS, null, GreenC, T_TPS,
            tps is { } tv ? (stale ? 0 : tv) : engineTps, null);

        // prefill 速度：llama.cpp 只在请求结束给（LastRequest），NInfer 在 5s 窗口行给（Live）。
        // 「上一请求」这个限定词放小字行，不放数值行 —— 数值行宽度有限，加长会被省略号截掉。
        var enginePf = isLive ? e.PrefillTokSPerSec : null;
        // 「算不算实时」与 tok/s 同一条判据；曲线那行也要用，所以在 switch 外先算出来。
        var pfStale = !_liveSinceOpen || !isLive || DateTime.Now - pfAt > StaleAfter;
        switch (pfFresh)
        {
            case LiveGenParser.Freshness.Live:
                // 不实时的留数灰显、标「上次」（同 tok/s）。
                SetValue(T_PREFILL, prefill is { } p1 ? $"{p1:F1} tok/s" : "—",
                    pfStale ? DimC : GreenC);
                SetNote(T_PREFILL, pfStale ? (prefill is null ? string.Empty : "上次")
                    : TtftNote(ttft, pfTok, null));
                break;
            case LiveGenParser.Freshness.LastRequest:
                // 「上一请求」的读数属于已经结束的那个请求，所以固定用非绿色的 CInfo + 小字写明来路。
                // 进程停了也保留（与 strata 一致）：靠颜色和小字区分「不是实时」，而不是靠清空。
                SetValue(T_PREFILL, prefill is { } p2 ? $"{p2:F1} tok/s" : "—", CInfo);
                SetNote(T_PREFILL, TtftNote(ttft, pfTok, "上一请求"));
                break;
            default:
                SetValue(T_PREFILL, enginePf is { } ep ? $"{ep:F1} tok/s" : "—",
                    enginePf is null ? DimC : GreenC);
                SetNote(T_PREFILL, enginePf != null ? "引擎自报" : string.Empty);
                break;
        }
        SetBar(T_PREFILL, null, GreenC, T_PREFILL,
            prefill is { } pv
                ? (pfFresh == LiveGenParser.Freshness.Live && !pfStale ? pv : 0)
                : enginePf, null);

        var dLive = _liveSinceOpen && isLive && draft is > 0;   // 曲线那行也要用
        switch (draftFresh)
        {
            case LiveGenParser.Freshness.Live:
                // 同 tok/s：开窗前回灌的历史行不算实时，只灰显数值不加绿；停下一律留数标「上次」。
                SetValue(T_DRAFT, draft is { } d ? $"{d:F1} %" : "—", dLive ? GreenC : DimC);
                SetNote(T_DRAFT, !dLive && draft is not null ? "上次" : string.Empty);
                break;
            case LiveGenParser.Freshness.LastRequest:
                // NInfer 的实时行里没有 draft 字段，只能取请求结束行 —— 必须写明不是实时。
                // 同 prefill：固定 CInfo 色 + 小字标来路，进程停了也保留；限定词放小字行，
                // 数值行加长会被 AutoEllipsis 截成「99.0 %（上一请...」。
                SetValue(T_DRAFT, draft is { } d3 ? $"{d3:F1} %" : "—", CInfo);
                SetNote(T_DRAFT, dAcc is { } a && dGen is { } g ? $"上一请求 · {a}/{g}" : "上一请求");
                break;
            default:
                SetValue(T_DRAFT, "—", DimC);
                SetNote(T_DRAFT, string.Empty);
                break;
        }
        SetBar(T_DRAFT, isLive && draft is { } dd && draftFresh != LiveGenParser.Freshness.None
            ? dd / 100.0 : null,
            draft is { } dd2 ? LoadColor(100 - dd2) : GreenC,
            T_DRAFT, draft is { } dd3 ? (dLive ? dd3 : 0) : null, 100);

        // ── 上下文填充：拿引擎自报的 max_context 算，满了会静默截断，所以 >85% 转黄、>95% 转红 ──
        var ctxTokens = e.PromptTokens is { } ept && e.Generated is { } eg ? ept + eg : (long?)null;
        var ctxFrac = ctxTokens is { } ctok && e.MaxContext is > 0 ? ctok / (double)e.MaxContext.Value : (double?)null;
        SetValue(T_CTX, e.MaxContext is { } mc
            ? ctxTokens is { } used ? $"{used / 1024.0:F0}K / {mc / 1024.0:F0}K" : $"— / {mc / 1024.0:F0}K"
            : "—",
            ctxFrac is { } cf ? CtxColor(cf * 100) : DimC);
        SetBar(T_CTX, ctxFrac, CtxColor((ctxFrac ?? 0) * 100), T_CTX, ctxFrac * 100, 100);
        SetNote(T_CTX, ctxFrac is { } cf2 ? $"{cf2 * 100:F0} %" : string.Empty);

        // ── PCIe：带宽看速率，代数/宽度看瓶颈（Gen5 x8 才是重点，速率是结果）──
        // 速率本机 LHM 的「GPU PCIe Rx / Tx」优先（不需要管理员），回退引擎自报；
        // 代数/宽度只有引擎自报有（LHM 不暴露），非 strata 就只显示速率。
        var link = e.PcieGen is { } gen2 && e.PcieWidth is { } wdth ? $"Gen{gen2} x{wdth}" : null;
        double? prx = s.PcieRxMbs ?? e.PcieRxMbs, ptx = s.PcieTxMbs ?? e.PcieTxMbs;
        // 大字取**任一个有速率的方向**：LHM 只报得到单向时（实测有只有 Tx 的情况），原先大字退成代数或「—」，
        // 小字行却在报 ↑速率 —— 同一块瓷砖两个数互相矛盾，读的人不知道该信哪个。
        var rate = prx is { } rx ? $"{rx:F1} MB/s" : ptx is { } tx ? $"{tx:F1} MB/s" : null;
        SetValue(T_PCIE, rate ?? link ?? "—", rate is null && link is null ? DimC : TextC);
        SetBar(T_PCIE, null, GreenC, T_PCIE, prx, null);
        // 单向缺失时只打那一边：原写法在 prx 为 null 时会吐出「↑3.6 · ↓ MB/s」。
        var dir = prx is { } rx2 && ptx is { } tx2 ? $"↑{tx2:F1} · ↓{rx2:F1} MB/s"
                : prx is { } rx3 ? $"↓{rx3:F1} MB/s"
                : ptx is { } tx3 ? $"↑{tx3:F1} MB/s" : string.Empty;
        SetNote(T_PCIE, Append(dir, link ?? string.Empty));

        // ── 空态归因 ──
        // 引擎不提供 /metrics 时，只有引擎这一个数据源的四格只剩一个「—」，而原因原先只写在底栏
        // 8pt 小字里说一次 —— 用户盯着一排「—」无从判断。与上面「服务未运行」「上次」同一套写法：
        // 原因就写在读数同一行的小字上（UI 评审 S4）。有 LHM 兜底的格子（显存/功耗上限）不在此列。
        // 401（密钥被拒）不是「没有这个端点」，别写错归因 —— 底栏照抄 Error 就够。
        if (!e.Available && e.Error is null)
            foreach (var ti in new[] { T_CTX, T_PREFILL, T_DRAFT, T_PCIE })
                if (_tiles[ti].Value.Text == "—") SetNote(ti, "该引擎无 /metrics");

        // ── 底栏 ──
        _statusLbl.Text = s.Error is { } err ? "⚠ " + err
            : s.Available ? string.Empty
            : "硬件监控未就绪…";
        _statusLbl.ForeColor = s.Error != null ? CWarn : DimC;

        // 读不到 CPU 温度/功耗时补一句为什么 —— 这条以前写成「非管理员才读不到」，是错的：
        // 真正的门是 PawnIO 驱动通道（LHM ≥0.9.6 才打得开 PawnIO 2.x 设备），且仍需管理员权限。
        var hint = s.CpuTempC == null || s.CpuPowerW == null
            ? " · CPU 温度/功耗需以管理员运行（依赖 PawnIO 驱动）"
            : string.Empty;
        _subLbl.Text = (s.GpuName is { } gn ? gn : "未检测到 GPU")
            + hint
            + (e.Available ? string.Empty
                : e.Error is { } ee ? " · " + ee
                : " · 该引擎不提供 /metrics，模型状态等引擎读数不可用");
    }

    /// <summary>占用率配色：越高越红。温度同理，按 70/85 两档。
    /// 上下文填充单独一档（85/95）—— 它到 100% 不是「慢」而是直接截断，告警阈值必须更早。</summary>
    private static Color LoadColor(double pct) => pct >= 90 ? RedC : pct >= 70 ? CWarn : GreenC;
    private static Color TempColor(double c) => c >= 85 ? RedC : c >= 70 ? CWarn : GreenC;
    private static Color CtxColor(double pct) => pct >= 95 ? RedC : pct >= 85 ? CWarn : GreenC;

    /// <summary>存活时长：过一天带上天数，否则 hh:mm:ss。</summary>
    private static string Fmt(TimeSpan t) => t.TotalDays >= 1
        ? $"{(int)t.TotalDays}天 {t.Hours:D2}:{t.Minutes:D2}:{t.Seconds:D2}"
        : $"{t.Hours:D2}:{t.Minutes:D2}:{t.Seconds:D2}";

    private void SetValue(int index, string text, Color? color = null)
    {
        var tile = _tiles[index];
        if (tile.Value.Text != text)
        {
            tile.Value.Text = text;
            tile.Reorder();   // 大字宽度是自己量的：改完文字立刻重排，备注才跟得上
        }
        tile.Value.ForeColor = color ?? TextC;
    }

    private void SetNote(int index, string text)
    {
        var l = _tiles[index].Note;
        if (l.Text != text) l.Text = text;
    }

    /// <summary>条 + 曲线一次喂完：<paramref name="value"/> 是原始量（写进 60 点历史），
    /// <paramref name="max"/> 是曲线的刻度上限（百分比给 100，显存给总量，功耗给上限，
    /// 没有绝对上限的给 null → 按窗口峰值自适应）。value 为 null 时该秒记一个断点。</summary>
    private void SetBar(int index, double? fraction, Color fill,
        int seriesIndex = -1, double? value = null, double? max = null)
    {
        var series = seriesIndex >= 0 ? Feed(seriesIndex, value, max) : null;
        _tiles[index].Bar.Set(fraction, fill, series);
    }

    /// <summary>推进并返回开窗以来的最大值。看瞬时值答不了「这一轮冲到多少」——
    /// 显存峰值决定下一轮会不会 OOM，温度峰值决定有没有撞墙。</summary>
    private double? Peak(int index, double? value)
    {
        if (value is not { } v) return _peak[index];
        if (_peak[index] is not { } old || v > old) _peak[index] = v;
        return _peak[index];
    }

    /// <summary>首 token 延迟：≥1 s 用秒、否则用毫秒 —— 长上下文的 5.5 s 与预热后的 412 ms 都要读得懂。</summary>
    private static string FmtTtft(double ms) => ms >= 1000 ? $"{ms / 1000:F1} s" : $"{ms:F0} ms";

    /// <summary>prefill 瓷砖的小字行：来路（可选）+ 首 token 延迟 + token 数，缺哪段跳哪段。</summary>
    private static string TtftNote(double? ms, long? tokens, string? prefix) =>
        Append(Append(prefix ?? string.Empty, ms is { } m ? $"首 token {FmtTtft(m)}" : string.Empty),
               tokens is { } t ? $"{t:N0} tok" : string.Empty);

    /// <summary>拼小字行：空段不收、不留下孤零零的分隔点。</summary>
    private static string Append(string head, string tail) =>
        head.Length == 0 ? tail : tail.Length == 0 ? head : head + " · " + tail;

    private void Ui(Action action) => UiThread.Post(this, action);

    private static void DisposeMetricsAsync(EngineMetrics? engine)
    {
        if (engine != null) _ = Task.Run(engine.Dispose);
    }

    /// <summary>还原上次的窗口位置/大小；落在任何一块屏幕的可见区域内才用，否则维持居中。</summary>
    private void RestoreBoundsFromState()
    {
        if (_ui.MonitorWindow is not { } r || r.Width <= 0 || r.Height <= 0) return;
        var rect = new Rectangle(r.X, r.Y, r.Width, r.Height);
        foreach (var sc in Screen.AllScreens)
            if (sc.WorkingArea.IntersectsWith(rect))
            {
                StartPosition = FormStartPosition.Manual;
                Bounds = rect;
                return;
            }
    }

    /// <summary>存几何与置顶。最小化时 Bounds 是屏外值，取 RestoreBounds。</summary>
    private void SaveWindowState()
    {
        var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        _ui.MonitorWindow = new UiState.Rect { X = b.X, Y = b.Y, Width = b.Width, Height = b.Height };
        _ui.MonitorTopMost = TopMost;
        _ui.Save(_appRoot);
    }

    /// <summary>右键菜单的「重置窗口位置」：回到默认尺寸并居中于父窗。</summary>
    private void ResetBounds()
    {
        WindowState = FormWindowState.Normal;
        ClientSize = DefaultClientSize;
        StartPosition = FormStartPosition.Manual;
        if (Owner is { } owner)
            Location = new Point(owner.Left + (owner.Width - Width) / 2, owner.Top + (owner.Height - Height) / 2);
        else
            CenterToScreen();
    }

    /// <summary>把本帧读数推进 60 点历史，并按需归一化导出。曲线不足 2 点返回 null（画不出线）。</summary>
    private double?[]? Feed(int index, double? value, double? max)
    {
        var h = _hist[index];
        h.Push(value);
        return h.Series(max);
    }

    private static string Pct(double? v) => v is { } x ? $"{x:F1} %" : "—";
}
