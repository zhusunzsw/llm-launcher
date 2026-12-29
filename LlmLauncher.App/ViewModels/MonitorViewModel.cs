using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Media;
using Avalonia.Threading;
using LlmLauncher.Core;
using LlmLauncher.Data;
using LlmLauncher.Services;

namespace LlmLauncher.ViewModels;

/// <summary>一块监控瓦片的绑定面。标题固定，数值/小字/条/曲线由 MonitorViewModel 每秒刷新。</summary>
public sealed class MetricTile : ObservableObject
{
    private static readonly IBrush DimBrush = new SolidColorBrush(Color.FromRgb(0x8b, 0x94, 0xa3));

    public MetricTile(int index, string title)
    {
        Index = index;
        Title = title;
        AutomationId = "tile-" + index.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
    }

    public int Index { get; }
    public string Title { get; }
    /// <summary>UIA 验收用稳定标识（PrintWindow + UIAutomation 读真实文本）。</summary>
    public string AutomationId { get; }

    private string _value = "—";
    public string Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value)) Raise(nameof(AccessibleName));
        }
    }

    private IBrush _valueBrush = DimBrush;
    public IBrush ValueBrush { get => _valueBrush; set => SetProperty(ref _valueBrush, value); }

    private string _note = string.Empty;
    public string Note
    {
        get => _note;
        set
        {
            if (SetProperty(ref _note, value))
            {
                Raise(nameof(NeedsAdmin));
                Raise(nameof(AccessibleName));
            }
        }
    }

    /// <summary>「需管理员」这类缺失不是没数据，是权限；视图层换成锁图标，省掉八格重复文案。</summary>
    public bool NeedsAdmin => _note == "需管理员";

    private double? _fraction;
    public double? Fraction
    {
        get => _fraction;
        set
        {
            if (SetProperty(ref _fraction, value))
            {
                Raise(nameof(HasValue));
                Raise(nameof(PercentText));
                Raise(nameof(AccessibleName));
            }
        }
    }

    /// <summary>环只在有读数时画：没读到时空环会被读成「0 %」。</summary>
    public bool HasValue => _fraction is not null;

    /// <summary>百分比读数（0..100，四舍五入）；没读数保持「—」，不伪造 0%。</summary>
    public string PercentText => _fraction is { } f
        ? (f * 100).ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + "%"
        : "—";

    /// <summary>UIA 根节点可读名：标题 + 当前读数；小字不进入可读名，避免把 02 区派生信息带进 01 硬件。</summary>
    public string AccessibleName => $"{Title} {Value}";

    private double?[]? _series;
    public double?[]? Series { get => _series; set => SetProperty(ref _series, value); }

    private Color _fill = Color.FromRgb(0x3f, 0xb9, 0x50);
    public Color Fill { get => _fill; set => SetProperty(ref _fill, value); }
}

/// <summary>
/// AV-08 独立性能监控窗 ViewModel。三路数据 + 存活时间，全部读 Core 快照，绝不在 UI 线程采样：
///   ① <see cref="SystemSampler"/>（LHM 后台线程，Computer 归它管，VM 绝不 new/Close）；
///   ② <see cref="EngineOutputHub.Snapshot"/>().Live（会话级 LiveGenParser 的解析结果）；
///   ③ <see cref="EngineMetrics"/>（每秒 GET /metrics，端点变了才重建轮询线程）；
///   ④ 运行会话的 StartedAt（LauncherService 记，面板不自己数秒）。
/// 传感器读不到一律 null → 文本「—」，绝不用 0 顶替；CPU 温度/功耗的 &gt;0 守卫在 Core 里。
/// </summary>
public sealed class MonitorViewModel : ObservableObject, IAsyncDisposable
{
    private const int T_STATE = 0, T_CPU = 1, T_MEM = 2, T_GPUL = 3, T_CPUT = 4, T_CPUP = 5;
    private const int T_GPUT = 6, T_VRAM = 7, T_GPUP = 8, T_DISK = 9, T_TPS = 10;
    private const int T_PREFILL = 11, T_DRAFT = 12, T_CTX = 13, T_PCIE = 14, T_UP = 15;
    private const int T_VMTEMP = 16, T_FAN = 17, T_CLK = 18, T_SSD = 19;
    private const int TileCount = 20;

    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(6);

    private static readonly Color Green = Color.FromRgb(0x3f, 0xb9, 0x50);
    private static readonly Color Red = Color.FromRgb(0xf8, 0x51, 0x49);
    private static readonly Color Warn = Color.FromRgb(0xd2, 0x99, 0x22);
    private static readonly Color TextColor = Color.FromRgb(0xd6, 0xdb, 0xe3);
    private static readonly Color DimColor = Color.FromRgb(0x8b, 0x94, 0xa3);
    private static readonly Color InfoColor = Color.FromRgb(0x9a, 0xa4, 0xb2);

    private static readonly IBrush GreenBrush = new SolidColorBrush(Green);
    private static readonly IBrush RedBrush = new SolidColorBrush(Red);
    private static readonly IBrush WarnBrush = new SolidColorBrush(Warn);
    private static readonly IBrush TextBrush = new SolidColorBrush(TextColor);
    private static readonly IBrush DimBrush = new SolidColorBrush(DimColor);
    private static readonly IBrush InfoBrush = new SolidColorBrush(InfoColor);

    private readonly LauncherService _launch;
    private readonly SystemSampler _sampler;
    private readonly UiState _ui;
    private readonly string _appRoot;
    private readonly INotificationService _notifications;
    private readonly DispatcherTimer _timer;
    private readonly History[] _hist;
    private readonly double?[] _peak = new double?[TileCount];
    private double _gpuPowerSum;
    private int _gpuPowerSamples;
    private DateTime _lastGpuPowerSampleAt;
    private readonly object _disposeGate = new();
    private Task? _disposeTask;
    /// <summary>会话级电量表：显卡 + CPU 的功耗读数积分；进程内累计，退出清零。</summary>
    private readonly EnergyMeter _meter = new();

    private EngineMetrics? _engine;
    private EngineTarget? _engineTarget;
    private ActiveRun? _activeRun;
    /// <summary>Hub 里开窗前已有的历史读数不算「本窗实时」；只有开窗后收到新行才置真。</summary>
    private volatile bool _liveSinceOpen;
    /// <summary>当前会话是否在跑（决定「看不见页面也继续采样」，电耗持续累计）。</summary>
    private bool _sessionLive;
    private bool _closing;
    private bool _disposed;

    private sealed record EngineTarget(long RunId, EngineEndpoint Endpoint, string? ApiKey, MetricsSchema Schema);

    /// <summary>给测速窗长稳场景用的温/功耗快照（只读最近一帧；采样线程与 Computer 归 SystemSampler 独占）。</summary>
    public (double? CpuTempC, double? GpuTempC, double? GpuPowerW)? SensorSnapshot()
    {
        try
        {
            var s = _sampler.Read();
            return (s.CpuTempC, s.GpuTempC, s.GpuPowerW);
        }
        catch { return null; }
    }

    internal MonitorViewModel(LauncherService launch, UiState ui, string appRoot, INotificationService notifications)
    {
        _launch = launch;
        _ui = ui;
        _appRoot = appRoot;
        _notifications = notifications;
        _sampler = new SystemSampler();   // 只调用 Core；Computer 由 SystemSampler 独占，VM 不碰

        Tiles = new ObservableCollection<MetricTile>(new[]
        {
            new MetricTile(T_STATE, "模型状态"),
            new MetricTile(T_CPU, "CPU 占用"),
            new MetricTile(T_MEM, "内存"),
            new MetricTile(T_GPUL, "GPU 利用率"),
            new MetricTile(T_CPUT, "CPU 温度"),
            new MetricTile(T_CPUP, "CPU 功耗"),
            new MetricTile(T_GPUT, "GPU 温度"),
            new MetricTile(T_VRAM, "显存"),
            new MetricTile(T_GPUP, "GPU 功耗"),
            new MetricTile(T_DISK, "磁盘 I/O"),
            new MetricTile(T_TPS, "解码速度"),
            new MetricTile(T_PREFILL, "Prefill 速度"),
            new MetricTile(T_DRAFT, "Draft 命中"),
            new MetricTile(T_CTX, "上下文"),
            new MetricTile(T_PCIE, "PCIe"),
            new MetricTile(T_UP, "模型存活时间"),
            new MetricTile(T_VMTEMP, "显存温度"),
            new MetricTile(T_FAN, "GPU 风扇"),
            new MetricTile(T_CLK, "GPU 频率"),
            new MetricTile(T_SSD, "SSD 温度"),
        });
        _hist = History.Make(TileCount);

        _activeRun = _launch.CurrentRun;
        _sessionLive = _activeRun?.State is RunState.Starting or RunState.Running or RunState.Stopping;
        WindowTitle = _activeRun?.Plan is { } plan ? $"性能监控 — {plan.EngineDisplay}" : "性能监控";
        SessionContextText = _activeRun?.Plan is { } initialPlan
            ? $"{initialPlan.ModelDisplay} · {initialPlan.EngineDisplay}"
            : "无运行会话 · 硬件指标仍可用";
        IsTopMost = _ui.MonitorTopMost;

        ClearPeaksCommand = new RelayCommand(_ => ClearPeaks());
        ResetBoundsCommand = new RelayCommand(_ => ResetBoundsRequested?.Invoke());

        _launch.Output.LineAdded += OnOutputLine;
        _launch.RunChanged += OnRunChanged;
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, OnTick);
        // 首帧由 AttachView 负责（进监控页 / 开独立壳都会调）；这里再刷一次会把同一条曲线推两遍。
        UpdateSampling();                // 会话已在跑就直接起表（电费从会话开始积）
    }

    /// <summary>16 块瓦片，索引与旧 MonitorForm 的 T_* 常量一一对应。</summary>
    public ObservableCollection<MetricTile> Tiles { get; }

    public long RunId => _activeRun?.RunId ?? 0;

    private string _windowTitle = "性能监控";
    public string WindowTitle { get => _windowTitle; set => SetProperty(ref _windowTitle, value); }

    private string _sessionContextText = "无运行会话 · 硬件指标仍可用";
    public string SessionContextText { get => _sessionContextText; set => SetProperty(ref _sessionContextText, value); }

    // #33 顶部白话摘要：模型是否运行 / 显存余量是否够；缺读数保持「—」。
    private string _plainModelStatusText = "未运行";
    public string PlainModelStatusText { get => _plainModelStatusText; private set => SetProperty(ref _plainModelStatusText, value); }
    private string _plainVramSummaryText = "—";
    public string PlainVramSummaryText { get => _plainVramSummaryText; private set => SetProperty(ref _plainVramSummaryText, value); }

    private bool _isTopMost;
    public bool IsTopMost { get => _isTopMost; set => SetProperty(ref _isTopMost, value); }

    private string _energyText = string.Empty;
    /// <summary>页头胶囊：累计电量与电费（进程内累计、退出清零；只有采样到读数才出现）。</summary>
    public string EnergyText { get => _energyText; set => SetProperty(ref _energyText, value); }

    private bool _hasEnergy;
    /// <summary>没有读数（传感器没通、引擎没自报）就整行不显示，不写 0。</summary>
    public bool HasEnergy { get => _hasEnergy; set => SetProperty(ref _hasEnergy, value); }

    private string _energyNote = string.Empty;
    public string EnergyNote { get => _energyNote; set => SetProperty(ref _energyNote, value); }

    private string _statusText = string.Empty;
    public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }

    private IBrush _statusBrush = DimBrush;
    public IBrush StatusBrush { get => _statusBrush; set => SetProperty(ref _statusBrush, value); }

    private string _statusSubText = string.Empty;
    public string StatusSubText { get => _statusSubText; set => SetProperty(ref _statusSubText, value); }

    private string _hardwareTip = string.Empty;
    /// <summary>页脚悬停：宿主机 GPU 型号（型号不直接铺在页脚文字里）。</summary>
    public string HardwareTip { get => _hardwareTip; set => SetProperty(ref _hardwareTip, value); }

    private string _gpuNameText = "GPU";
    /// <summary>GPU 主卡卡头：显卡名（采样未给出时回退 GPU）。</summary>
    public string GpuNameText { get => _gpuNameText; private set => SetProperty(ref _gpuNameText, value); }

    private string _gpuTotalText = string.Empty;
    /// <summary>GPU 主卡卡头：显存总量（由 GpuMemTotalMib 换算 GB，缺读数留空）。</summary>
    public string GpuTotalText { get => _gpuTotalText; private set => SetProperty(ref _gpuTotalText, value); }

    private string _gpuPowerStatsText = "均值 — · 峰值 —";
    /// <summary>GPU 功耗副行：开窗以来均值与峰值（缺读数写 —，峰值由 ClearPeaks 清空）。</summary>
    public string GpuPowerStatsText { get => _gpuPowerStatsText; private set => SetProperty(ref _gpuPowerStatsText, value); }

    private string _vramMainText = "—";
    /// <summary>显存列大数字（已用 GiB），与 VramUnitText 分开给不同字号。</summary>
    public string VramMainText { get => _vramMainText; private set => SetProperty(ref _vramMainText, value); }

    private string _vramUnitText = string.Empty;
    /// <summary>显存列后缀（/ 总量 GiB · 百分比），缺读数留空。</summary>
    public string VramUnitText { get => _vramUnitText; private set => SetProperty(ref _vramUnitText, value); }

    private bool _engineNoticeInfoOpen;
    public bool EngineNoticeInfoOpen { get => _engineNoticeInfoOpen; set => SetProperty(ref _engineNoticeInfoOpen, value); }

    private bool _engineNoticeWarnOpen;
    public bool EngineNoticeWarnOpen { get => _engineNoticeWarnOpen; set => SetProperty(ref _engineNoticeWarnOpen, value); }

    private string _engineNoticeTitle = string.Empty;
    public string EngineNoticeTitle { get => _engineNoticeTitle; set => SetProperty(ref _engineNoticeTitle, value); }

    private string _engineNoticeBody = string.Empty;
    public string EngineNoticeBody { get => _engineNoticeBody; set => SetProperty(ref _engineNoticeBody, value); }

    private bool _adminNoticeVisible;
    public bool AdminNoticeVisible { get => _adminNoticeVisible; set => SetProperty(ref _adminNoticeVisible, value); }

    public ICommand ClearPeaksCommand { get; }
    public ICommand ResetBoundsCommand { get; }

    /// <summary>右键菜单「重置窗口位置」——几何归视图管，VM 只发信号。</summary>
    internal event Action? ResetBoundsRequested;

    // ---------- 生命周期 / 线程桥 ----------

    /// <summary>当前挂着的视图数（监控页 + 可选独立壳）；0 表示不刷新界面，运行会话仍积分能耗。</summary>
    private int _viewCount;

    private void OnTick(object? sender, EventArgs e)
    {
        if (_closing || _disposed) return;
        if (_viewCount == 0)
        {
            var run = _activeRun;
            if (run?.State is not (RunState.Starting or RunState.Running or RunState.Stopping)) return;
            var sensors = _sampler.Read();
            var metrics = Engine(run)?.Read() ?? EngineMetrics.Snapshot.None;
            AccumulateEnergyOnly(_meter, sensors.GpuPowerW, metrics.GpuPowerW, sensors.CpuPowerW, DateTime.Now);
            return;
        }
        Refresh();
    }

    /// <summary>Hub 在后台线程发新行；只翻一个 volatile 标志，不碰控件也不另喂解析器。</summary>
    private void OnOutputLine(EngineLogEntry entry)
    {
        if (_activeRun?.RunId == entry.RunId) _liveSinceOpen = true;
    }

    private void OnRunChanged(ActiveRun _) => UiPost(() => ApplyLatestRun());

    private void ApplyLatestRun()
    {
        if (_closing || _disposed) return;
        ApplyRun(_launch.CurrentRun);
    }

    private void ApplyRun(ActiveRun? run)
    {
        if (_closing || _disposed) return;
        var switched = _activeRun?.RunId != run?.RunId;
        if (switched) _liveSinceOpen = false;
        _activeRun = run;
        if (switched)
        {
            }
        _sessionLive = run?.State is RunState.Starting or RunState.Running or RunState.Stopping;
        UpdateSampling();
        if (switched)
        {
            DisposeMetricsAsync(_engine);
            _engine = null;
            _engineTarget = null;
            Array.Clear(_peak, 0, _peak.Length);
            _gpuPowerSum = 0;
            _gpuPowerSamples = 0;
            _lastGpuPowerSampleAt = default;
            foreach (var history in _hist) history.Clear();
        }
        WindowTitle = run?.Plan is { } plan ? $"性能监控 — {plan.EngineDisplay}" : "性能监控";
        SessionContextText = run?.Plan is { } currentPlan
            ? $"{currentPlan.ModelDisplay} · {currentPlan.EngineDisplay}"
            : "无运行会话 · 硬件指标仍可用";
        Refresh();
    }

    private void UiPost(Action action)
    {
        if (_closing || _disposed) return;
        try
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_closing || _disposed) return;
                try { action(); }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
            });
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    /// <summary>EM-01：采样由可见性驱动 —— 监控页与独立壳各算一份引用，最后一个离开才停表。</summary>
    internal void AttachView()
    {
        if (++_viewCount != 1 || _disposed) return;
        Refresh();
        UpdateSampling();
    }

    internal void DetachView()
    {
        if (_viewCount == 0) return;
        --_viewCount;
        UpdateSampling();
    }

    /// <summary>会话在跑就继续采样（电费按「启动以来」积分，看不见页面也不能停表）；没人看且没会话才停。</summary>
    private void UpdateSampling()
    {
        if (_disposed) return;
        _sampler.ViewActive = _viewCount > 0;   // IR-09：没人看时降采样，节省 LHM 全量 Update
        _sampler.SessionActive = _sessionLive;  // P1：会话结束且没人看时连 Update 也跳过
        var wanted = _viewCount > 0 || _sessionLive;
        if (wanted && !_timer.IsEnabled) _timer.Start();
        else if (!wanted && _timer.IsEnabled) _timer.Stop();
    }

    /// <summary>视图在 Closed 里调用；写入的是 App 注入的那一份 UiState，键与主窗互不覆盖。</summary>
    internal void SaveGeometry(UiState.Rect rect)
    {
        if (_disposed) return;
        _ui.MonitorWindow = rect;
        _ui.MonitorTopMost = IsTopMost;
        _ui.Save(_appRoot);
    }

    public ValueTask DisposeAsync()
    {
        lock (_disposeGate)
        {
            _disposeTask ??= DisposeCoreAsync();
            return new ValueTask(_disposeTask);
        }
    }

    private async Task DisposeCoreAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            _closing = true;
            _timer.Stop();
            _launch.Output.LineAdded -= OnOutputLine;
            _launch.RunChanged -= OnRunChanged;
            DisposeMetricsAsync(_engine);
            _engine = null;
        }
        await _sampler.DisposeAsync().ConfigureAwait(false);
    }

    private void ClearPeaks()
    {
        Array.Clear(_peak, 0, _peak.Length);
        Refresh();
        _notifications.Show("性能监控", "本轮峰值已清零");
    }

    // ---------- 电量（进程级累计，见 Core/EnergyMeter）----------

    /// <summary>只算显卡与 CPU 的实际功耗读数，不推算整机与电源损耗；进程退出即清零，不做持久化。</summary>
    private void UpdateEnergy(double? gpuW, double? cpuW, bool live, DateTime now)
    {
        if (live) _meter.Sample(gpuW, cpuW, now);
        if (!_meter.HasReading)
        {
            HasEnergy = false;
            EnergyText = string.Empty;
            return;
        }
        var wh = _meter.TotalWh;
        var price = _ui.Electricity.PricePerKwh;
        var cost = wh / 1000.0 * price;
        // 几厘钱时写四位小数会一直显示 0.0000，不如直说「不到一分」
        var money = price <= 0 ? string.Empty
            : cost >= 0.01 ? $" · {Money(cost, _ui.Electricity.Currency)}"
            : cost > 0 ? " · ＜¥0.01" : string.Empty;
        EnergyText = $"累计 {WhText(wh)}{money}";
        EnergyNote = price > 0
            ? $"电价 {Money(price, _ui.Electricity.Currency)}/kWh · 按显卡与 CPU 的实际功耗积分，不含整机损耗 · 进程内累计，退出清零"
            : "按显卡与 CPU 的实际功耗积分，不含整机损耗 · 进程内累计，退出清零（未设电价，只显示 Wh）";
        HasEnergy = true;
    }

    private static void AccumulateEnergyOnly(EnergyMeter meter, double? sensorGpuW, double? engineGpuW,
        double? cpuW, DateTime now)
        => meter.Sample(sensorGpuW ?? engineGpuW, cpuW, now);

    private static string WhText(double wh) => wh switch
    {
        >= 1000 => $"{wh / 1000:F2} kWh",
        >= 10 => $"{wh:F1} Wh",
        _ => $"{wh:F2} Wh",   // 刚开几分钟只有零点几 Wh，F1 会一直显示 0.0
    };

    /// <summary>金额按量级给小数位：一元以上 2 位、一分以上 3 位，再小给 4 位（一次会话常常只有几厘）。</summary>
    private static string Money(double amount, string? currency)
    {
        var code = (currency ?? string.Empty).Trim().ToUpperInvariant();
        var prefix = code.Length == 0
            ? CultureInfo.CurrentCulture.NumberFormat.CurrencySymbol
            : code switch
            {
                "CNY" or "JPY" => "¥",
                "USD" => "$",
                "EUR" => "€",
                "GBP" => "£",
                "HKD" => "HK$",
                "TWD" => "NT$",
                _ => code + " ",
            };
        var decimals = amount >= 1 ? 2 : amount >= 0.01 ? 3 : 4;
        return prefix + amount.ToString("F" + decimals, CultureInfo.InvariantCulture);
    }

    // ---------- 三路数据 → 16 瓦片 ----------

    /// <summary>端点没变就复用轮询线程，别每秒 Dispose+new。</summary>
    private EngineMetrics? Engine(ActiveRun? run)
    {
        var live = run?.State is RunState.Starting or RunState.Running or RunState.Stopping;
        var schema = run?.Plan?.Capabilities.Metrics ?? MetricsSchema.None;
        var metrics = live && schema != MetricsSchema.None;
        var target = metrics && run?.Plan?.Endpoint is { } endpoint
            ? new EngineTarget(run.RunId, endpoint, run.Plan.ApiKey, schema)
            : null;
        if (target != _engineTarget)
        {
            DisposeMetricsAsync(_engine);
            _engine = target is { } t ? new EngineMetrics(t.Endpoint, t.ApiKey, t.Schema) : null;
            _engineTarget = target;
        }
        return _engine;
    }

    private void Refresh()
    {
        if (_closing || _disposed) return;

        var s = _sampler.Read();
        var run = _activeRun;
        var isLive = run?.State is RunState.Starting or RunState.Running or RunState.Stopping;
        var e = Engine(run)?.Read() ?? EngineMetrics.Snapshot.None;
        var output = _launch.Output.Snapshot();
        var logLive = output.RunId == (run?.RunId ?? 0) ? output.Live : EngineLiveSnapshot.Empty;
        var now = DateTime.Now;
        UpdateRequests(e, isLive);

        // ── 0 模型状态：状态 + 阶段 + 进度 ──
        double? liveLoadPct = logLive.LoadPercent, liveLoadGib = logLive.LoadGib;
        long? liveRead = logLive.PromptRead, liveReadTotal = logLive.PromptTotal;
        var liveGen = logLive.Generated;
        var liveHit = logLive.ExpertCacheHitPct;

        var loadPct = e.LoadPercent ?? (e.State == "loading" ? liveLoadPct : null);
        var loadGib = e.LoadGib ?? (e.State == "loading" ? liveLoadGib : null);
        var read = e.PromptRead ?? liveRead;
        var readTotal = e.PromptTotal ?? liveReadTotal;
        var gen = e.Generated ?? liveGen;

        double? progress = null;
        var phase = string.Empty;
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
            if (e.MaxTokens is { } mx && mx > 0)
            {
                progress = g / (double)mx;
                phase = $"{g:N0} / {mx:N0} tokens";
            }
            else if (e.State is "generating" or "reading")
                phase = $"已生成 {g:N0} tokens";
        }

        var stateText = e.State switch
        {
            "loading" => "加载中",
            "reading" => "读取提示词",
            "generating" => "生成中",
            "idle" => "空闲",
            "unloaded" => "未载入",
            "asleep" => "休眠",
            _ => null,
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
                       : stateText ?? runStateText ?? "—";
        SetValue(T_STATE, shownState,
            stateText is "generating" or "reading" or "loading" ? GreenBrush
            : run?.State == RunState.Failed || stopFailed ? RedBrush
            : stateText != null || runStateText != null ? TextBrush : DimBrush);
        // 环心显示百分比（progress），括号里只给 token 进度；无进度时环心与状态都走「—」，不写 0%。
        SetNote(T_STATE, progress is not null ? phase : (run?.Error ?? phase));
        SetBar(T_STATE, progress, Green);

        // ── 1/2 CPU 占用、内存 ──
        SetValue(T_CPU, Pct(s.CpuLoadPct), s.CpuLoadPct is { } cl ? LoadColor(cl) : TextBrush);
        SetBar(T_CPU, s.CpuLoadPct is { } cl2 ? cl2 / 100.0 : null, LoadFill(s.CpuLoadPct ?? 0),
            T_CPU, s.CpuLoadPct, 100);
        SetNote(T_CPU, Peak(T_CPU, s.CpuLoadPct) is { } cpk ? $"峰 {cpk:F0} %" : string.Empty);

        var memUsed = s.MemUsedGb;
        var memTotal = s.MemTotalGb;
        var memFrac = memUsed is { } mu && memTotal is { } mt && mt > 0 ? mu / mt : (double?)null;
        SetValue(T_MEM, memUsed is { } u && memTotal is { } tot ? $"{u:F1} / {tot:F1} GB" : "—",
            memFrac is { } mfc ? LoadColor(mfc * 100) : DimBrush);
        SetBar(T_MEM, memFrac, LoadFill(memFrac is { } mf ? mf * 100 : 0), T_MEM, memFrac * 100, 100);
        var memFree = s.MemAvailGb
                   ?? (memTotal is { } mt2 && memUsed is { } mu2 ? mt2 - mu2 : (double?)null);
        // 大字撤掉后，占用/总量挪进小字行（环里只剩百分比）。
        SetNote(T_MEM, memUsed is { } mu3 && memTotal is { } mt3
            ? $"{mu3:F1}/{mt3:F1} GB · 余 {(memFree ?? mt3 - mu3):F1} GB"
            : string.Empty);

        // ── 4 CPU 温度 / 5 CPU 功耗（传感器 null 不写 0，读不到显示「—」+ 归因）──
        SetValue(T_CPUT, s.CpuTempC is { } ct ? $"{ct:F0} °C" : "—", s.CpuTempC is { } ct2 ? TempColor(ct2) : DimBrush);
        SetBar(T_CPUT, s.CpuTempC is { } ct3 ? ct3 / 100.0 : null, TempFill(s.CpuTempC ?? 0), T_CPUT, s.CpuTempC, 100);
        SetNote(T_CPUT, Peak(T_CPUT, s.CpuTempC) is { } ctp ? $"峰值 {ctp:F0} °C" : "需管理员");

        SetValue(T_CPUP, s.CpuPowerW is { } cp ? $"{cp:F1} W" : "—", s.CpuPowerW is null ? DimBrush : TextBrush);
        SetBar(T_CPUP, null, Green, T_CPUP, s.CpuPowerW, null);
        SetNote(T_CPUP, s.CpuPowerW is null ? "需管理员" : string.Empty);

        // ── 3 GPU 利用率 / 6 GPU 温度 / 7 显存 / 8 GPU 功耗 ──
        SetValue(T_GPUL, Pct(s.GpuLoadPct), s.GpuLoadPct is { } gl ? LoadColor(gl) : TextBrush);
        SetBar(T_GPUL, s.GpuLoadPct is { } gl2 ? gl2 / 100.0 : null, LoadFill(s.GpuLoadPct ?? 0),
            T_GPUL, s.GpuLoadPct, 100);
        SetNote(T_GPUL, Peak(T_GPUL, s.GpuLoadPct) is { } gpk ? $"峰 {gpk:F0} %" : string.Empty);

        var vramUsed = s.GpuMemUsedMib;
        var vramTotal = s.GpuMemTotalMib;
        var vramFrac = vramUsed is { } vu && vramTotal is { } vt && vt > 0 ? vu / vt : (double?)null;
        if (vramUsed is { } v1 && vramTotal is { } v2 && v2 > 0)
        {
            var usedGib = v1 / 1024.0;
            var totalGib = v2 / 1024.0;
            var vramPct = vramFrac is { } vf0 ? $" · {vf0 * 100:F0}%" : string.Empty;
            SetValue(T_VRAM, $"{usedGib:F1} / {totalGib:F1} GiB{vramPct}",
                vramFrac is { } vfc ? LoadColor(vfc * 100) : DimBrush);
            VramMainText = $"{usedGib:F1}";
            VramUnitText = $"/ {totalGib:F1} GiB{vramPct}";
        }
        else
        {
            SetValue(T_VRAM, "—", DimBrush);
            VramMainText = "—";
            VramUnitText = string.Empty;
        }
        SetBar(T_VRAM, vramFrac, LoadFill(vramFrac is { } vf ? vf * 100 : 0), T_VRAM, vramFrac * 100, 100);
        string vramNote;
        if (e.ExpertCacheMib is { } ecm)
            vramNote = e.ExpertSlots is { } es ? $"{es:N0} slots · {ecm / 1024.0:F1} GB" : $"专家缓存 {ecm / 1024.0:F1} GB";
        else if (e.ExpertSlots is { } es2)
            vramNote = e.ExpertTotal is { } et ? $"{es2:N0}/{et:N0} slots" : $"{es2:N0} slots";
        else
            vramNote = vramFrac is { } ? $"余 {(vramTotal!.Value - vramUsed!.Value) / 1024.0:F1} GB" : string.Empty;
        if (vramUsed is { } v3 && vramTotal is { } v4)
            vramNote = Append($"{v3 / 1024.0:F1}/{v4 / 1024.0:F1} GB", vramNote);
        if (e.SpillMib is { } spill) vramNote = Append(vramNote, $"落盘 {spill / 1024.0:F1} GB");
        if (liveHit is { } hit) vramNote = Append(vramNote, $"命中 {hit:F0} %");
        SetNote(T_VRAM, Peak(T_VRAM, s.GpuMemUsedMib) is { } vpk
            ? Append(vramNote, $"峰 {vpk / 1024.0:F1} GB") : vramNote);
        PlainModelStatusText = BuildPlainModelSummary(run, stateText, stopFailed);
        PlainVramSummaryText = BuildPlainVramSummary(vramUsed, vramTotal);

        SetValue(T_GPUT, s.GpuTempC is { } gt ? $"{gt:F0} °C" : "—", s.GpuTempC is { } gt2 ? TempColor(gt2) : DimBrush);
        SetBar(T_GPUT, s.GpuTempC is { } gt3 ? gt3 / 100.0 : null, TempFill(s.GpuTempC ?? 0), T_GPUT, s.GpuTempC, 100);
        SetNote(T_GPUT, Peak(T_GPUT, s.GpuTempC) is { } gtp ? $"峰值 {gtp:F0} °C" : string.Empty);

        // 一格里只放一个事实：结温、风扇、频率拆成独立格（等宽列里塞多个值必然挤成一团）。
        SetValue(T_VMTEMP, s.GpuMemTempC is { } jt ? $"{jt:F0} °C" : "—",
            s.GpuMemTempC is { } jt2 ? TempColor(jt2) : DimBrush);
        SetNote(T_VMTEMP, s.GpuMemTempC is null ? "NVIDIA 才给" : string.Empty);
        SetBar(T_VMTEMP, s.GpuMemTempC is { } vmt ? vmt / 100.0 : null, TempFill(s.GpuMemTempC ?? 0),
            T_VMTEMP, s.GpuMemTempC, 100);

        var gpuPower = s.GpuPowerW ?? e.GpuPowerW;
        var gpLimit = e.GpuPowerLimitW;
        SetValue(T_GPUP, gpuPower is { } gp ? $"{gp:F1} W" : "—", gpuPower is null ? DimBrush : TextBrush);
        SetBar(T_GPUP, gpuPower is { } gp2 && gpLimit is { } lim2 && lim2 > 0 ? gp2 / lim2 : null,
            gpLimit is { } lim3 ? LoadFill((gpuPower ?? 0) / lim3 * 100) : Green, T_GPUP, gpuPower, gpLimit);
        var powerPeak = Peak(T_GPUP, gpuPower);
        // 均值按秒采样累计：Refresh 还会被切页/开关独立壳/状态变化/ClearPeaks 额外调用，
        // 直接用调用次数加权会把均值拉偏；900ms 门槛保证一次 1s tick 只记一笔。
        if (gpuPower is { } powerSample && now - _lastGpuPowerSampleAt >= TimeSpan.FromMilliseconds(900))
        {
            _gpuPowerSum += powerSample;
            _gpuPowerSamples++;
            _lastGpuPowerSampleAt = now;
        }
        var powerAvg = _gpuPowerSamples > 0 ? _gpuPowerSum / _gpuPowerSamples : (double?)null;
        GpuPowerStatsText = $"均值 {(powerAvg is { } pa ? $"{pa:F1} W" : "—")} · 峰值 {(powerPeak is { } pp ? $"{pp:F1} W" : "—")}";
        SetNote(T_GPUP, Append(Append(gpLimit is { } l ? $"上限 {l:F0} W" : string.Empty,
            powerPeak is { } gpp ? $"峰 {gpp:F0} W" : string.Empty),
            s.GpuPowerW is null && e.GpuPowerW is not null ? "引擎自报" : string.Empty));

        SetValue(T_FAN, s.GpuFanPct is { } fan ? $"{fan:F0} %" : "—", s.GpuFanPct is null ? DimBrush : TextBrush);
        // 风扇 0 % 是真读数（停转），不是「读不到」—— 单独标出来，免得被当成坏了。
        SetNote(T_FAN, s.GpuFanPct switch { null => string.Empty, 0 => "停转", _ => string.Empty });
        SetBar(T_FAN, s.GpuFanPct is { } fanPct ? Math.Clamp(fanPct, 0, 100) / 100.0 : null,
            LoadFill(s.GpuFanPct ?? 0), T_FAN, s.GpuFanPct, 100);

        SetValue(T_CLK, s.GpuClockMhz is { } mhz ? $"{mhz:N0} MHz" : "—", s.GpuClockMhz is null ? DimBrush : TextBrush);
        SetNote(T_CLK, string.Empty);
        SetBar(T_CLK, null, Green, T_CLK, s.GpuClockMhz, null);

        // SSD 温度：SMART 走物理盘句柄，非管理员枚举不到盘 → null
        SetValue(T_SSD, s.SsdTempC is { } ssdT ? $"{ssdT:F0} °C" : "—", s.SsdTempC is { } ssdT2 ? TempColor(ssdT2) : DimBrush);
        SetNote(T_SSD, s.SsdTempC is null ? "需管理员" : string.Empty);
        SetBar(T_SSD, s.SsdTempC is { } sst ? sst / 100.0 : null, TempFill(s.SsdTempC ?? 0),
            T_SSD, s.SsdTempC, 100);

        // 电费：只有会话在跑才积分；哪一路没读数就不计那一路（CPU 功耗要管理员，读不到是常态）。
        // 没启动模型也要能看电费：监控页开着就按本机功率积分（「累计」），有会话时才是「启动以来」。
        UpdateEnergy(gpuPower, s.CpuPowerW, isLive || _viewCount > 0, now);

        // ── 9 磁盘 I/O（宽格，读写平级）──
        double? dr = s.DiskReadMbs ?? e.DiskReadMbs, dw = s.DiskWriteMbs ?? e.DiskWriteMbs;
        SetValue(T_DISK,
            dr is { } r && dw is { } w ? $"{r:F1} / {w:F1} MB/s"
            : dr is { } r2 ? $"{r2:F1} MB/s"
            : dw is { } w2 ? $"{w2:F1} MB/s" : "—",
            dr is null && dw is null ? DimBrush : TextBrush);
        SetBar(T_DISK, null, Green, T_DISK, dr, null);
        SetNote(T_DISK, dr is not null && dw is not null ? "读 / 写"
            : dr is not null ? "读" : dw is not null ? "写" : "需管理员");

        // ── 15 模型存活时间 ──
        var uptime = run is { StartedAt: { } started } && run.State is RunState.Running or RunState.Stopping
            ? now - started
            : (TimeSpan?)null;
        if (uptime is { } up)
        {
            SetValue(T_UP, Fmt(up), GreenBrush);
            SetNote(T_UP, run?.StartedAt is { } st ? $"启动于 {st:HH:mm:ss}" : string.Empty);
        }
        else
        {
            SetValue(T_UP, "—", DimBrush);
            SetNote(T_UP, run?.State switch
            {
                RunState.Starting => "启动中",
                RunState.Stopped => "服务已停止",
                RunState.Failed => "服务启动/运行失败",
                _ => "服务未运行",
            });
        }
        SetBar(T_UP, null, Green);

        // ── 10/11/12 三路实时读数 ──
        var tps = logLive.TokSPerSec;
        var tpsFresh = logLive.TokSFreshness;
        var tpsAt = logLive.TokSAt;
        var prefill = logLive.PrefillTokSPerSec;
        var pfFresh = logLive.PrefillFreshness;
        var pfAt = logLive.PrefillAt;
        var pfTok = logLive.PrefillTokens;
        var ttft = logLive.PrefillMs;
        var draft = logLive.DraftPct;
        var draftFresh = logLive.DraftFreshness;
        var dAcc = logLive.DraftAccepted;
        var dGen = logLive.DraftGenerated;

        var stale = !_liveSinceOpen || !isLive || tpsFresh != LiveGenParser.Freshness.Live
                    || now - tpsAt > StaleAfter;
        var engineTps = isLive && e.State == "generating" ? e.TokSPerSec : null;
        if (tps is { } t && !stale)
        {
            SetValue(T_TPS, $"{t:F1} tok/s", GreenBrush);
            SetNote(T_TPS, Peak(T_TPS, t) is { } pk ? $"峰 {pk:F1} tok/s" : string.Empty);
        }
        else if (engineTps is { } et)
        {
            SetValue(T_TPS, $"{et:F1} tok/s", GreenBrush);
            SetNote(T_TPS, "引擎自报");
        }
        else if (tps is { } last)
        {
            SetValue(T_TPS, $"{last:F1} tok/s", DimBrush);
            SetNote(T_TPS, "上次");
        }
        else
        {
            SetValue(T_TPS, "—", DimBrush);
            SetNote(T_TPS, string.Empty);
        }
        // stale 喂 0（时间轴继续走、线落基线），只有「从没读到过」才 null（断线）
        SetBar(T_TPS, null, Green, T_TPS, tps is { } tv ? (stale ? 0 : tv) : engineTps, null);

        var enginePf = isLive ? e.PrefillTokSPerSec : null;
        var pfStale = !_liveSinceOpen || !isLive || now - pfAt > StaleAfter;
        switch (pfFresh)
        {
            case LiveGenParser.Freshness.Live:
                SetValue(T_PREFILL, prefill is { } p1 ? $"{p1:F1} tok/s" : "—", pfStale ? DimBrush : GreenBrush);
                SetNote(T_PREFILL, pfStale
                    ? prefill is null ? string.Empty : "上次"
                    : TtftNote(ttft, pfTok, ReuseText(e.ReusedTokens)));
                break;
            case LiveGenParser.Freshness.LastRequest:
                SetValue(T_PREFILL, prefill is { } p2 ? $"{p2:F1} tok/s" : "—", InfoBrush);
                SetNote(T_PREFILL, TtftNote(ttft, pfTok, ReuseText(e.ReusedTokens) is { Length: > 0 } rs ? "上一请求 · " + rs : "上一请求"));
                break;
            default:
                SetValue(T_PREFILL, enginePf is { } ep ? $"{ep:F1} tok/s" : "—", enginePf is null ? DimBrush : GreenBrush);
                SetNote(T_PREFILL, enginePf != null ? "引擎自报" : string.Empty);
                break;
        }
        SetBar(T_PREFILL, null, Green, T_PREFILL,
            prefill is { } pv ? (pfFresh == LiveGenParser.Freshness.Live && !pfStale ? pv : 0) : enginePf, null);

        var dLive = _liveSinceOpen && isLive && draft is > 0;
        switch (draftFresh)
        {
            case LiveGenParser.Freshness.Live:
                SetValue(T_DRAFT, draft is { } d ? $"{d:F1} %" : "—", dLive ? GreenBrush : DimBrush);
                SetNote(T_DRAFT, !dLive && draft is not null ? "上次" : string.Empty);
                break;
            case LiveGenParser.Freshness.LastRequest:
                SetValue(T_DRAFT, draft is { } d3 ? $"{d3:F1} %" : "—", InfoBrush);
                SetNote(T_DRAFT, dAcc is { } a && dGen is { } gg ? $"上一请求 · {a}/{gg}" : "上一请求");
                break;
            default:
                SetValue(T_DRAFT, "—", DimBrush);
                SetNote(T_DRAFT, string.Empty);
                break;
        }
        SetBar(T_DRAFT, isLive && draft is { } dd && draftFresh != LiveGenParser.Freshness.None ? dd / 100.0 : null,
            draft is { } dd2 ? LoadFill(100 - dd2) : Green, T_DRAFT, draft is { } dd3 ? (dLive ? dd3 : 0) : null, 100);

        // ── 13 上下文填充：完整上下文优先；缺上限时显示 KV 计数器 ──
        var context = FormatContext(e);
        SetValue(T_CTX, context.Value, context.Fraction is { } cf ? CtxColor(cf * 100) : DimBrush);
        SetNote(T_CTX, context.Note);
        SetBar(T_CTX, context.Fraction, CtxFill((context.Fraction ?? 0) * 100), T_CTX, context.Fraction * 100, 100);

        // ── 14 PCIe（宽格）──
        var link = e.PcieGen is { } gen2 && e.PcieWidth is { } wdth ? $"Gen{gen2} x{wdth}" : null;
        double? prx = s.PcieRxMbs ?? e.PcieRxMbs, ptx = s.PcieTxMbs ?? e.PcieTxMbs;
        var rate = prx is { } rx ? $"{rx:F1} MB/s" : ptx is { } tx ? $"{tx:F1} MB/s" : null;
        SetValue(T_PCIE, rate ?? link ?? "—", rate is null && link is null ? DimBrush : TextBrush);
        SetBar(T_PCIE, null, Green, T_PCIE, prx, null);
        // 窄格里不再重复单位：值那行已经有 MB/s
        var dir = prx is { } rx2 && ptx is { } tx2 ? $"↑{tx2:F0} · ↓{rx2:F0}"
                : prx is { } rx3 ? $"↓{rx3:F0}"
                : ptx is { } tx3 ? $"↑{tx3:F0}" : string.Empty;
        SetNote(T_PCIE, Append(dir, link ?? string.Empty));

        // ── 一次归因（#49）：同一原因只在页面级 Alert 说明一次；格内只剩 — / 极短原因 ──
        var notice = DescribeEngineNotice(isLive, e);
        EngineNoticeTitle = notice.Visible ? notice.Title : string.Empty;
        EngineNoticeBody = notice.Visible ? notice.Body : string.Empty;
        EngineNoticeWarnOpen = notice.Visible && notice.Warning;
        EngineNoticeInfoOpen = notice.Visible && !notice.Warning;
        AdminNoticeVisible = s.Error is null && (s.CpuTempC is null || s.CpuPowerW is null);
        HardwareTip = s.GpuName ?? "未检测到 GPU";
        GpuNameText = string.IsNullOrWhiteSpace(s.GpuName) ? "GPU" : s.GpuName;
        GpuTotalText = s.GpuMemTotalMib is { } totalMib && totalMib > 0
            ? $"· {totalMib / 1024.0:F0} GB" : string.Empty;

        // ── 底栏 ──
        StatusText = s.Error is { } err ? "硬件采样异常：" + err
            : s.Available ? "硬件监控正常"
            : "硬件监控未就绪…";
        StatusBrush = s.Error != null ? WarnBrush : DimBrush;
        StatusSubText = (isLive ? "引擎在线 · " : string.Empty)
            + (s.Error is not null ? "硬件采样异常" : s.Available ? "硬件采样正常" : "硬件采样未就绪");
    }

    private readonly record struct EngineNotice(bool Visible, bool Warning, string Title, string Body);

    /// <summary>#49 页面级一次归因：无会话 / 无 /metrics / 读失败 / 无 requests 字段，每种原因只写一次。</summary>
    private static EngineNotice DescribeEngineNotice(bool isLive, EngineMetrics.Snapshot e)
    {
        if (!isLive)
            return new EngineNotice(true, false,
                "服务未运行 · 仅显示本机采样",
                "模型状态、解码 / Prefill / Draft 命中与上下文读数需在启动服务后提供。");
        if (!e.Available)
            return e.Error is { Length: > 0 } err
                ? new EngineNotice(true, true, "引擎 /metrics 读取失败", err)
                : new EngineNotice(true, true,
                    "该引擎无 /metrics",
                    "端点不可达或未配置，模型状态 / Prefill / Draft / 上下文不可用；本机硬件读数正常显示。");
        if (e.Requests is null)
            return new EngineNotice(true, false,
                "该引擎的 /metrics 不提供请求记录",
                "requests 字段缺失；引擎速度与硬件读数正常显示，请求表已隐藏。");
        return default;
    }

    private readonly record struct ContextDisplay(string Value, string Note, double? Fraction);

    /// <summary>同一帧决定上下文数值、说明和比例，避免 KV 回退被第二次赋值覆盖。</summary>
    private static ContextDisplay FormatContext(EngineMetrics.Snapshot e)
    {
        var ctxTokens = e.PromptTokens is { } prompt ? prompt + (e.Generated ?? 0) : (long?)null;
        var fraction = ctxTokens is { } used && e.MaxContext is > 0
            ? used / (double)e.MaxContext.Value : (double?)null;
        if (e.MaxContext is { } mc)
        {
            return new ContextDisplay(ctxTokens is { } displayTokens
                ? $"{displayTokens / 1024.0:F0}K / {mc / 1024.0:F0}K"
                : $"— / {mc / 1024.0:F0}K",
                ctxTokens is { } noteTokens
                ? $"{ShortTokens(noteTokens)} / {ShortTokens(mc)}"
                : string.Empty, fraction);
        }
        if (e.PromptTokens is { } kvTokens)
        {
            return new ContextDisplay($"KV {kvTokens / 1024.0:F1}K tok", "KV 占用 · 上限未知", null);
        }
        return new ContextDisplay("—", string.Empty, null);
    }

    /// <summary>直接验收绑定到上下文格的格式化结果；不构造 VM，不启动硬件采样或 Dispatcher。</summary>
    internal static void RunSelfTest()
    {
        static void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException("MonitorViewModel selftest failed: " + name);
        }

        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var kv = FormatContext(EngineMetrics.Snapshot.None with { PromptTokens = 2048 });
            Check(kv.Value == "KV 2.0K tok" && kv.Note == "KV 占用 · 上限未知" && kv.Fraction is null,
                "KV tokens survive missing max context");
            var complete = FormatContext(EngineMetrics.Snapshot.None with
                { PromptTokens = 2048, Generated = 1024, MaxContext = 8192 });
            Check(complete.Value == "3K / 8K" && complete.Note == "3.1K / 8.2K"
                  && complete.Fraction == 0.375, "complete context includes generated tokens");
            var noGenerated = FormatContext(EngineMetrics.Snapshot.None with
                { PromptTokens = 2048, MaxContext = 8192 });
            Check(noGenerated.Value == "2K / 8K" && noGenerated.Fraction == 0.25,
                "missing generated counter preserves prompt usage");
            var limitOnly = FormatContext(EngineMetrics.Snapshot.None with { MaxContext = 8192 });
            Check(limitOnly.Value == "— / 8K" && limitOnly.Note == string.Empty
                  && limitOnly.Fraction is null, "limit alone does not fabricate usage");
            var missing = FormatContext(EngineMetrics.Snapshot.None);
            Check(missing.Value == "—" && missing.Note == string.Empty && missing.Fraction is null,
                "missing context has no value or fraction");

            var energy = new EnergyMeter();
            var start = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc);
            AccumulateEnergyOnly(energy, null, 100, null, start);
            AccumulateEnergyOnly(energy, null, null, null, start.AddMinutes(30));
            AccumulateEnergyOnly(energy, null, 100, 50, start.AddHours(1));
            Check(Math.Abs(energy.GpuWh - 50) < 0.001 && Math.Abs(energy.CpuWh - 25) < 0.001,
                "hidden energy sampling preserves fallback and null sample timing");

            var noSessionNotice = DescribeEngineNotice(false, EngineMetrics.Snapshot.None);
            Check(noSessionNotice.Visible && !noSessionNotice.Warning
                  && noSessionNotice.Title == "服务未运行 · 仅显示本机采样", "no session notice");
            var noMetricsNotice = DescribeEngineNotice(true, EngineMetrics.Snapshot.None);
            Check(noMetricsNotice.Visible && noMetricsNotice.Warning
                  && noMetricsNotice.Title == "该引擎无 /metrics", "no metrics notice");
            var metricsFailNotice = DescribeEngineNotice(true,
                EngineMetrics.Snapshot.None with { Error = "API key 被拒（/metrics 401）" });
            Check(metricsFailNotice.Visible && metricsFailNotice.Warning
                  && metricsFailNotice.Body == "API key 被拒（/metrics 401）", "metrics failure keeps real error");
            var noReqNotice = DescribeEngineNotice(true, EngineMetrics.Snapshot.None with { Available = true });
            Check(noReqNotice.Visible && !noReqNotice.Warning
                  && noReqNotice.Title == "该引擎的 /metrics 不提供请求记录", "no requests notice");
            var healthyNotice = DescribeEngineNotice(true, EngineMetrics.Snapshot.None with
                { Available = true, Requests = Array.Empty<EngineMetrics.RequestRecord>() });
            Check(!healthyNotice.Visible || healthyNotice.Title.Length == 0, "healthy has no notice");

            Check(DescribeRequests(false, EngineMetrics.Snapshot.None, 0).Note == "服务未运行",
                "requests no session");
            Check(DescribeRequests(true, EngineMetrics.Snapshot.None, 0).Note == "该引擎无 /metrics"
                  && DescribeRequests(true, EngineMetrics.Snapshot.None, 0).EmptyText == string.Empty,
                "requests no metrics hides empty table");
            var noReqArr = EngineMetrics.Snapshot.None with { Available = true };
            Check(DescribeRequests(true, noReqArr, 0).Note == "该引擎的 /metrics 不提供请求记录"
                  && DescribeRequests(true, noReqArr, 0).EmptyText == string.Empty,
                "requests missing array hides empty table");
            var emptyArr = EngineMetrics.Snapshot.None with
                { Available = true, Requests = Array.Empty<EngineMetrics.RequestRecord>() };
            Check(DescribeRequests(true, emptyArr, 0).Note == "还没有完成的请求"
                  && DescribeRequests(true, emptyArr, 0).EmptyText.Length > 0,
                "requests empty array guides next step");
            Check(DescribeRequests(true, emptyArr, 3).Note == "3 条 · 最近在前",
                "requests count summary");

            // #33 白话摘要：缺读数不伪造；模型状态按真实会话/引擎状态。
            Check(BuildPlainModelSummary(null, null, false) == "未运行", "no run summary");
            Check(BuildPlainModelSummary(new ActiveRun(1, RunState.Starting, null, null, null, false, null), null, false) == "启动中", "starting summary");
            Check(BuildPlainModelSummary(new ActiveRun(1, RunState.Running, null, null, null, false, null), "生成中", false) == "运行中（生成中）", "generating summary");
            Check(BuildPlainModelSummary(new ActiveRun(1, RunState.Running, null, null, null, false, null), null, false) == "运行中", "running without metrics");
            Check(BuildPlainModelSummary(new ActiveRun(1, RunState.Running, null, null, null, false, null), "空闲", true) == "运行中（停止失败）", "stop failed summary");
            Check(BuildPlainVramSummary(null, 16384) == "—" && BuildPlainVramSummary(1024, null) == "—"
                  && BuildPlainVramSummary(1024, 0) == "—", "vram missing stays dash");
            Check(BuildPlainVramSummary(10240, 16384) == "充足 · 余 6.0 GB", "vram ample");
            Check(BuildPlainVramSummary(15000, 16384) == "偏紧 · 余 1.4 GB", "vram tight");
            Check(BuildPlainVramSummary(16100, 16384) == "不足 · 余 0.3 GB", "vram low");
        }
        finally { CultureInfo.CurrentCulture = previousCulture; }
    }

    // ---------- MO-02 最近请求表：strata 的 /metrics.requests，其他引擎整表降级 ----------

    private IReadOnlyList<EngineMetrics.RequestRecord>? _lastRequests;
    private IReadOnlyList<RequestRow> _requestRows = Array.Empty<RequestRow>();
    private string _requestsNote = "服务未运行";
    private string _requestsEmptyText = string.Empty;
    private bool _hasRequestRows;

    public IReadOnlyList<RequestRow> RequestRows
    {
        get => _requestRows;
        private set => SetProperty(ref _requestRows, value);
    }

    public bool HasRequestRows { get => _hasRequestRows; private set => SetProperty(ref _hasRequestRows, value); }

    public string RequestsNote { get => _requestsNote; private set => SetProperty(ref _requestsNote, value); }

    /// <summary>空态说明：只有需要引导下一步时才非空；不支持的引擎保持隐藏，不教用户去对话。</summary>
    public string RequestsEmptyText
    {
        get => _requestsEmptyText;
        private set
        {
            if (SetProperty(ref _requestsEmptyText, value)) Raise(nameof(HasRequestsEmpty));
        }
    }

    public bool HasRequestsEmpty => _requestsEmptyText.Length > 0;

    private readonly record struct RequestDisplay(string Note, string EmptyText);

    /// <summary>#33 白话摘要：模型是否在运行（进程与会话状态为真实读数，不伪造）。</summary>
    private static string BuildPlainModelSummary(ActiveRun? run, string? stateText, bool stopFailed)
    {
        if (run is null) return "未运行";
        return run.State switch
        {
            RunState.Running when stopFailed => "运行中（停止失败）",
            RunState.Running => stateText is { Length: > 0 } ? $"运行中（{stateText}）" : "运行中",
            RunState.Starting => "启动中",
            RunState.Stopping => "停止中",
            _ => "未运行",
        };
    }

    /// <summary>#33 白话摘要：显存余量是否够；缺任一读数返回「—」。</summary>
    private static string BuildPlainVramSummary(double? usedMib, double? totalMib)
    {
        if (usedMib is not { } used || totalMib is not { } total || total <= 0) return "—";
        var free = Math.Max(0, total - used);
        var ratio = free / total;
        var word = ratio >= 0.15 ? "充足" : ratio >= 0.05 ? "偏紧" : "不足";
        return $"{word} · 余 {free / 1024.0:F1} GB";
    }

    /// <summary>最近请求四态：#49 要求不支持请求记录的引擎不显示空表、也不教用户去启动对话。</summary>
    private static RequestDisplay DescribeRequests(bool isLive, EngineMetrics.Snapshot e, int rowCount)
    {
        if (!isLive)
            return new RequestDisplay("服务未运行", "启动服务并完成一次对话后，这里按请求显示最近记录。");
        if (e.Requests is null)
            return e.Available
                ? new RequestDisplay("该引擎的 /metrics 不提供请求记录", string.Empty)
                : new RequestDisplay("该引擎无 /metrics", string.Empty);
        return rowCount > 0
            ? new RequestDisplay($"{rowCount} 条 · 最近在前", string.Empty)
            : new RequestDisplay("还没有完成的请求", "服务运行中且提供请求记录；发起一次对话后，这里按请求累积。");
    }

    /// <summary>只在引擎给出新的一帧请求列表时重建行（引用不同 = 引擎侧 1s 轮询换过帧，内容未必变）。</summary>
    private void UpdateRequests(EngineMetrics.Snapshot e, bool isLive)
    {
        var display = DescribeRequests(isLive, e, e.Requests?.Count ?? 0);
        RequestsNote = display.Note;
        RequestsEmptyText = display.EmptyText;

        if (e.Requests is null)
        {
            _lastRequests = null;
            if (_requestRows.Count > 0) RequestRows = Array.Empty<RequestRow>();
            HasRequestRows = false;
            return;
        }

        if (ReferenceEquals(e.Requests, _lastRequests)) return;
        _lastRequests = e.Requests;

        var rows = new List<RequestRow>(e.Requests.Count);
        for (var i = 0; i < e.Requests.Count; i++) rows.Add(RequestRow.From(e.Requests[i]));
        RequestRows = rows;
        HasRequestRows = rows.Count > 0;
    }

    /// <summary>表格一行：只放已格式化的显示串，XAML 直接绑，不在视图层做换算。</summary>
    public sealed class RequestRow
    {
        public string Time { get; init; } = "—";
        public string Status { get; init; } = "—";
        public string Prompt { get; init; } = "—";
        public string Reused { get; init; } = "—";
        public string Output { get; init; } = "—";
        public string Tps { get; init; } = "—";
        public string Ttft { get; init; } = "—";
        public string Duration { get; init; } = "—";

        public static RequestRow From(EngineMetrics.RequestRecord r) => new()
        {
            Time = r.StartedAt == default ? "—" : r.StartedAt.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
            Status = r.Finish switch
            {
                "stop" or "eos" => "完成",
                "length" => "最大词元",
                "cancel" => "取消",
                null or "" => "—",
                var other => other,
            },
            Prompt = r.PromptTokens is { } p ? p.ToString("N0", CultureInfo.InvariantCulture) : "—",
            Reused = r.Reused is { } ru ? ru.ToString("N0", CultureInfo.InvariantCulture) : "—",
            Output = r.OutputTokens is { } o ? o.ToString("N0", CultureInfo.InvariantCulture) : "—",
            Tps = r.DecodeTokSPerSec is { } t ? t.ToString("F1", CultureInfo.InvariantCulture) : "—",
            Ttft = r.PromptMs is { } ms ? FmtTtft(ms) : "—",
            Duration = r.DurationS > 0 ? r.DurationS.ToString("F1", CultureInfo.InvariantCulture) + " s" : "—",
        };
    }

    // ---------- 瓦片写入助手 ----------

    private void SetValue(int index, string text, IBrush? brush = null)
    {
        var tile = Tiles[index];
        tile.Value = text;
        tile.ValueBrush = brush ?? TextBrush;
    }

    private void SetNote(int index, string text) => Tiles[index].Note = text;

    private void SetBar(int index, double? fraction, Color fill,
        int seriesIndex = -1, double? value = null, double? max = null)
    {
        var series = seriesIndex >= 0 ? Feed(seriesIndex, value, max) : null;
        var tile = Tiles[index];
        tile.Fraction = fraction;
        tile.Fill = fill;
        tile.Series = series;
    }

    private double? Peak(int index, double? value)
    {
        if (value is not { } v) return _peak[index];
        if (_peak[index] is not { } old || v > old) _peak[index] = v;
        return _peak[index];
    }

    private double?[]? Feed(int index, double? value, double? max)
    {
        var h = _hist[index];
        h.Push(value);
        return h.Series(max);
    }

    private static IBrush LoadColor(double pct) => pct >= 90 ? RedBrush : pct >= 70 ? WarnBrush : GreenBrush;
    private static IBrush TempColor(double c) => c >= 85 ? RedBrush : c >= 70 ? WarnBrush : GreenBrush;
    private static IBrush CtxColor(double pct) => pct >= 95 ? RedBrush : pct >= 85 ? WarnBrush : GreenBrush;

    private static Color LoadFill(double pct) => pct >= 90 ? Red : pct >= 70 ? Warn : Green;
    private static Color TempFill(double c) => c >= 85 ? Red : c >= 70 ? Warn : Green;
    private static Color CtxFill(double pct) => pct >= 95 ? Red : pct >= 85 ? Warn : Green;

    private static string Pct(double? v) => v is { } x ? $"{x:F1} %" : "—";

    /// <summary>短串：17,408 → 17.0K（环中心放不下完整数字，右侧两行给全量）。</summary>
    private static string ShortTokens(long tokens) => tokens >= 1_000_000
        ? $"{tokens / 1_000_000.0:F1}M"
        : tokens >= 1_000 ? $"{tokens / 1000.0:F1}K" : tokens.ToString("N0", CultureInfo.InvariantCulture);
    private static string Fmt(TimeSpan t) => t.TotalDays >= 1
        ? $"{(int)t.TotalDays}天 {t.Hours:D2}:{t.Minutes:D2}:{t.Seconds:D2}"
        : $"{t.Hours:D2}:{t.Minutes:D2}:{t.Seconds:D2}";
    private static string FmtTtft(double ms) => ms >= 1000 ? $"{ms / 1000:F1} s" : $"{ms:F0} ms";
    private static string TtftNote(double? ms, long? tokens, string? prefix) =>
        Append(Append(prefix ?? string.Empty, ms is { } m ? $"首 token {FmtTtft(m)}" : string.Empty),
               tokens is { } tk ? $"{tk:N0} tok" : string.Empty);
    /// <summary>本请求被 prefix 缓存复用的词元数（strata 的 live.reused）；拿不到就空串，不写 0。</summary>
    private static string ReuseText(long? reused) => reused is > 0 ? $"复用 {reused:N0} tok" : string.Empty;

    private static string Append(string head, string tail) =>
        head.Length == 0 ? tail : tail.Length == 0 ? head : head + " · " + tail;

    private static void DisposeMetricsAsync(EngineMetrics? engine)
    {
        if (engine != null) _ = Task.Run(engine.Dispose);
    }

    /// <summary>60 点环形历史：归一化到 0..1，null 项原样保留（断线），有效点不足 2 返回 null。</summary>
    private sealed class History
    {
        private readonly double?[] _buf;
        private int _next;
        private int _count;

        private History(int capacity) => _buf = new double?[capacity];

        public static History[] Make(int n)
        {
            var arr = new History[n];
            for (var i = 0; i < n; i++) arr[i] = new History(60);
            return arr;
        }

        public void Push(double? value)
        {
            _buf[_next] = value;
            _next = (_next + 1) % _buf.Length;
            if (_count < _buf.Length) _count++;
        }

        public void Clear()
        {
            Array.Clear(_buf, 0, _buf.Length);
            _next = 0;
            _count = 0;
        }

        public double?[]? Series(double? max)
        {
            if (_count < 2) return null;

            var start = (_next - _count + _buf.Length) % _buf.Length;
            var valid = 0;
            var peak = 0.0;
            for (var i = 0; i < _count; i++)
            {
                var v = _buf[(start + i) % _buf.Length];
                if (v is { } d)
                {
                    valid++;
                    if (d > peak) peak = d;
                }
            }
            if (valid < 2) return null;

            var scale = max is { } m && m > 0 ? m : peak > 0 ? peak : 1.0;
            var result = new double?[_count];
            for (var i = 0; i < _count; i++)
            {
                var value = _buf[(start + i) % _buf.Length];
                result[i] = value is { } d ? d / scale : null;
            }
            return result;
        }
    }
}
