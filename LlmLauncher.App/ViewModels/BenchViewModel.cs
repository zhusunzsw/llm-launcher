using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using TKCode.Arc;
using LlmLauncher.Core;
using LlmLauncher.Dialogs;
using LlmLauncher.Services;

namespace LlmLauncher.ViewModels;

/// <summary>测速结果表的一行。各列文本在构造时按旧 WinForms 的 F()/格式化口径定格，
/// 视图只负责把字符串画出来，避免 Arc 自绘表格的格式化差异。</summary>
public sealed class BenchRow
{
    public string Scene { get; }
    public string SceneTitle { get; }
    public string SceneTag { get; }
    public string DisplayLabel => SceneTag.Length > 0 ? $"{SceneTitle} · {SceneTag}" : SceneTitle;
    public bool Failed { get; }
    public bool Cancelled { get; }
    public string PromptTok { get; }
    public string OutTok { get; }
    public string Concurrency { get; }
    public string Rounds { get; }
    public string TtftMed { get; }
    public string PrefillMed { get; }
    public string DecodeMed { get; }
    public string DecodeBest { get; }
    public string DecodeP95 { get; }
    // BO-01 新增（不进 13 列主表，只在选中详情展示，全量进 CSV）
    public string DecodeMean { get; }
    public string DecodeStd { get; }
    public string ColdStart { get; }
    public string ItlP50 { get; }
    public string ItlP95 { get; }
    public string Tpot { get; }
    public string E2e { get; }
    public string MatrixSnapshot { get; }
    public string SpecAccepted { get; }
    public string CachePct { get; }
    public string NoteText { get; }
    public IBrush NoteBrush { get; }
    public string NoteTooltip { get; }

    // 选中联动曲线/趋势用的原始数据（不出现在表格列里）
    public IReadOnlyList<(double AtTok, double TokS)> Curve { get; }
    public string Source { get; }
    public string HistoryFingerprint { get; }
    /// <summary>本行在 CSV 里的时间戳（BO-05 跨行对比要靠它找上一次运行）。</summary>
    public string Stamp { get; }

    private static readonly IBrush NormalBrush = SemanticBrushes.FromRgb(LogClassify.Info);
    private static readonly IBrush WarnBrush = SemanticBrushes.FromRgb(LogClassify.Warn);
    private static readonly IBrush ErrorBrush = SemanticBrushes.FromRgb(LogClassify.Err);
    private static readonly IBrush DimBrush = SemanticBrushes.FromRgb(new LogRgb(107, 118, 134));

    private BenchRow(BenchScenarioResult r)
    {
        Scene = r.Name;
        Failed = r.Failed;
        Cancelled = r.Cancelled;
        (SceneTitle, SceneTag) = SplitScene(r.Name);
        PromptTok = F(r.PromptTokens, "N0");
        OutTok = F(r.CompletionMed >= 0 ? r.CompletionMed : r.OutTokens, "N0");
        Concurrency = r.Concurrency > 1 ? "×" + r.Concurrency.ToString(CultureInfo.InvariantCulture) : "1";
        Rounds = r.Rounds > 0 ? r.Rounds.ToString(CultureInfo.InvariantCulture) : "-";
        TtftMed = F(r.TtftMed, "N0");
        PrefillMed = F(r.PrefillMed, "N0");
        DecodeMed = F(r.DecodeMed, "N1");
        DecodeBest = F(r.DecodeBest, "N1");
        DecodeP95 = F(r.DecodeP95, "N1");
        DecodeMean = F(r.DecodeMean, "N1");
        DecodeStd = F(r.DecodeStd, "N1");
        ColdStart = string.IsNullOrEmpty(r.ColdStart) ? "-" : r.ColdStart;
        ItlP50 = F(r.ItlP50Med, "N0");
        ItlP95 = F(r.ItlP95Med, "N0");
        Tpot = F(r.TpotMed, "N1");
        E2e = F(r.E2eMed, "N0");
        MatrixSnapshot = string.IsNullOrEmpty(r.MatrixSnapshot) ? "-" : r.MatrixSnapshot;
        SpecAccepted = r.SpecAccepted;
        CachePct = r.CachePct >= 0 ? F(r.CachePct, "N1") : "-";
        NoteText = r.Failed ? "失败：" + r.Error : r.Cancelled ? "已取消" : r.Notes;
        NoteBrush = r.Failed ? ErrorBrush : r.Cancelled ? DimBrush
            : NoteText.Contains("⚠", StringComparison.Ordinal) ? WarnBrush : NormalBrush;
        NoteTooltip = NoteText;
        Curve = r.Curve;
        Source = r.Source;
        HistoryFingerprint = r.HistoryFingerprint;
        Stamp = r.Stamp;
    }

    private static (string Title, string Tag) SplitScene(string name)
    {
        foreach (var corpus in new[] { "数数字", "随机四位数", "散文", "自定义语料" })
        {
            var prefix = corpus + " pp≈";
            if (!name.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var rest = name[prefix.Length..];
            var split = rest.IndexOf(' ');
            if (split <= 0 || !int.TryParse(rest[..split], NumberStyles.None, CultureInfo.InvariantCulture, out var pp)) continue;
            var outPart = rest[(split + 1)..];
            if (!outPart.StartsWith('出')) continue;
            var outDigits = outPart[1..];
            if (outDigits.Length == 0 || !outDigits.All(char.IsDigit)) continue;
            var tag = pp >= 1024 ? $"{pp / 1024d:0.#}K" : pp.ToString(CultureInfo.InvariantCulture);
            return (corpus, tag);
        }
        return (name, string.Empty);
    }

    public static BenchRow FromResult(BenchScenarioResult r) => new(r);

    private static string F(double v, string fmt) => v < 0 ? "-" : v.ToString(fmt, CultureInfo.InvariantCulture);
}

/// <summary>曲线/趋势图的一个点。Value = 实时读数；Mean = 均值虚线（每个点都带同一个值，
/// 两条序列共用 ItemsSource，因此 X 分类天然对齐）。</summary>
public sealed class BenchChartPoint
{
    public BenchChartPoint(string label, double value, double mean)
    {
        Label = label;
        Value = value;
        Mean = mean;
    }

    public string Label { get; }
    public double Value { get; }
    public double Mean { get; }
}

public sealed class BenchLogEntry
{
    public BenchLogEntry(string text, IBrush brush)
    {
        Text = text;
        Brush = brush;
    }

    public string Text { get; }
    public IBrush Brush { get; }
}

/// <summary>空态卡里的当前预设 Chips（真实来自当前档位与待选项）。</summary>
public sealed class BenchPlanChip
{
    public BenchPlanChip(string text, bool isAccent = false)
    {
        Text = text;
        IsAccent = isAccent;
    }

    public string Text { get; }
    public bool IsAccent { get; }
}

/// <summary>AV-07 测速窗的逻辑宿主：包装 Core 的 BenchmarkService/BenchmarkRunner/BenchOptions，
/// 只暴露界面需要的状态与命令。所有 Core 事件在 Run 线程触发，统一经 UiPost 回 UI 线程。</summary>
public sealed class BenchViewModel : ObservableObject, IDisposable
{
    private readonly LauncherService _launch;
    private readonly ConfigService _cfg;
    private readonly INotificationService _notifications;
    private readonly IDialogService _dialogs;
    private readonly Action<string, string, string>? _audit;
    private readonly BenchmarkConfig _benchCfg;
    private readonly string _appRoot;
    private readonly string _stateRoot;
    private readonly long _runId;
    private readonly LaunchPlan _plan;
    private readonly BenchmarkService _svc;
    private readonly Func<(double? CpuTempC, double? GpuTempC, double? GpuPowerW)?>? _sensorProbe;
    private readonly object _sessionGate = new();
    private Visual? _dialogOwner;

    private BenchmarkRunner? _runner;
    private CancellationTokenSource? _readyCts;
    private List<(DateTime At, double TokS)>? _trendRaw;
    private bool _invalid;
    private bool _allDoneReceived;
    private bool _closing;
    private bool _disposed;
    private int _logLineCount;
    /// <summary>引擎会话启动后的首跑 = 冷；本窗口（单 RunId）只标一次。</summary>
    private bool _coldPending = true;
    private readonly DispatcherTimer _elapsedTimer;
    private DateTime _runStartedAt;
    private bool _hasAttemptedRun;
    private bool _stopRequested;
    private BenchRow? _selectedRow;

    private const int MaxLogLines = 2000;
    private const int LogTrimChunk = 200;
    private const int ReadyWaitSeconds = 120;
    private const int ReadyPollMs = 1000;

    public const string EmptyMessage = "尚未运行 · 点「开始」后每个场景一行结果";
    public const string CurveEmptyLabel = "选择结果行查看逐段速度";
    public const string CurveTitlePrefix = "decode 逐段速度 — ";
    public const string CurveHintSuffix = "每 50 token 一段，能看出换页塌陷/收尾掉速";

    private static readonly IBrush StatusNormal = SemanticBrushes.FromRgb(LogClassify.Info);
    private static readonly IBrush StatusWarnBrush = SemanticBrushes.FromRgb(LogClassify.Warn);
    private static readonly IBrush StatusError = SemanticBrushes.FromRgb(LogClassify.Err);
    private static readonly IBrush StatusOk = SemanticBrushes.FromRgb(LogClassify.Ok);

    public BenchViewModel(
        ConfigService cfg,
        LauncherService launch,
        INotificationService notifications,
        IDialogService dialogs,
        long runId,
        LaunchPlan plan,
        Func<(double? CpuTempC, double? GpuTempC, double? GpuPowerW)?>? sensorProbe = null,
        Action<string, string, string>? audit = null)
    {
        _cfg = cfg;
        _launch = launch;
        _notifications = notifications;
        _dialogs = dialogs;
        _audit = audit;
        _benchCfg = cfg.LoadSnapshot().Config.Benchmark ?? new BenchmarkConfig();
        _appRoot = cfg.AppRoot;
        _stateRoot = cfg.StateRoot;
        _runId = runId;
        _plan = plan;
        _sensorProbe = sensorProbe;   // 长稳场景的温/功耗探针；监控窗没开就为 null（结果里注明未采）
        _svc = new BenchmarkService(launch.Output, runId);
        _elapsedTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, (_, _) => UpdateElapsed());

        RoundsText = Math.Clamp(_benchCfg.Rounds, 1, 10).ToString(CultureInfo.InvariantCulture);
        MaxTokensText = _benchCfg.MaxTokens.ToString(CultureInfo.InvariantCulture);
        TimeoutText = _benchCfg.TimeoutSeconds.ToString(CultureInfo.InvariantCulture);
        CanEditCustom = !string.IsNullOrWhiteSpace(_benchCfg.Prompt);
        UseCount = UseRandom = UseProse = UseShort = UseReuse = UsePaging = true;
        Use4K = Use16K = true;
        UseCc2 = UseCc4 = true;
        Level = BenchLevel.Standard;
        UpdateLevelEnable();

        StartCommand = new RelayCommand(_ => _ = StartAsync());
        StopCommand = new RelayCommand(_ => Stop());
        OpenHistoryCommand = new RelayCommand(_ => _ = OpenHistoryAsync());
        ToggleTrendCommand = new RelayCommand(_ => ToggleTrend());
        ToggleOptionsCommand = new RelayCommand(_ => IsOptionsOpen = !IsOptionsOpen);
        ToggleLogCommand = new RelayCommand(_ => IsLogOpen = !IsLogOpen);

        _launch.RunChanged += OnRunChanged;
        PropertyChanged += OnBenchPropertyChanged;
        SetStatus(_runId > 0 ? "服务已就绪" : "未启动服务", StatusNormal);
        RefreshPlanSummary();
    }

    public long RunId => _runId;

    internal void Attach(Visual owner) => _dialogOwner = owner;

    // ---------- 绑定属性 ----------
    public ObservableCollection<BenchRow> Rows { get; } = new();
    public ObservableCollection<BenchChartPoint> CurvePoints { get; } = new();
    public ObservableCollection<BenchChartPoint> TrendPoints { get; } = new();
    public ObservableCollection<BenchLogEntry> Logs { get; } = new();
    public ObservableCollection<BenchPlanChip> PlanChips { get; } = new();

    private BenchLevel _level;
    public BenchLevel Level
    {
        get => _level;
        private set
        {
            if (SetProperty(ref _level, value))
            {
                Raise(nameof(IsFast));
                Raise(nameof(IsStandard));
                Raise(nameof(IsFull));
                Raise(nameof(LevelIndex));
                UpdateLevelEnable();
            }
        }
    }

    public bool IsFast => Level == BenchLevel.Fast;
    public bool IsStandard => Level == BenchLevel.Standard;
    public bool IsFull => Level == BenchLevel.Full;
    public int LevelIndex
    {
        get => Level switch
        {
            BenchLevel.Fast => 0,
            BenchLevel.Standard => 1,
            _ => 2,
        };
        set
        {
            if (value is >= 0 and <= 2) SetLevel((BenchLevel)value);
        }
    }

    private bool _canEditStd = true;
    public bool CanEditStd
    {
        get => _canEditStd;
        private set => SetProperty(ref _canEditStd, value);
    }

    private bool _canEditFull;
    public bool CanEditFull
    {
        get => _canEditFull;
        private set => SetProperty(ref _canEditFull, value);
    }

    private bool _canEditCustom;
    public bool CanEditCustom
    {
        get => _canEditCustom;
        private set => SetProperty(ref _canEditCustom, value);
    }

    private bool _useCount;
    public bool UseCount { get => _useCount; set => SetProperty(ref _useCount, value); }
    private bool _useRandom;
    public bool UseRandom { get => _useRandom; set => SetProperty(ref _useRandom, value); }
    private bool _useProse;
    public bool UseProse { get => _useProse; set => SetProperty(ref _useProse, value); }
    private bool _useCustom;
    public bool UseCustom { get => _useCustom; set => SetProperty(ref _useCustom, value); }
    private bool _use128;
    public bool Use128 { get => _use128; set => SetProperty(ref _use128, value); }
    private bool _use4K;
    public bool Use4K { get => _use4K; set => SetProperty(ref _use4K, value); }
    private bool _use16K;
    public bool Use16K { get => _use16K; set => SetProperty(ref _use16K, value); }
    private bool _use64K;
    public bool Use64K { get => _use64K; set => SetProperty(ref _use64K, value); }
    private bool _useShort;
    public bool UseShort { get => _useShort; set => SetProperty(ref _useShort, value); }
    private bool _useCc2;
    public bool UseCc2 { get => _useCc2; set => SetProperty(ref _useCc2, value); }
    private bool _useCc4;
    public bool UseCc4 { get => _useCc4; set => SetProperty(ref _useCc4, value); }
    private bool _useCc8;
    public bool UseCc8 { get => _useCc8; set => SetProperty(ref _useCc8, value); }
    private bool _useReuse;
    public bool UseReuse { get => _useReuse; set => SetProperty(ref _useReuse, value); }
    private bool _usePaging;
    public bool UsePaging { get => _usePaging; set => SetProperty(ref _usePaging, value); }
    private bool _useLongRun;
    public bool UseLongRun { get => _useLongRun; set => SetProperty(ref _useLongRun, value); }
    private string _longRunMinutesText = "5";
    public string LongRunMinutesText { get => _longRunMinutesText; set => SetProperty(ref _longRunMinutesText, value); }
    private bool _useSuite;
    public bool UseSuite { get => _useSuite; set => SetProperty(ref _useSuite, value); }

    private string _roundsText = "3";
    public string RoundsText { get => _roundsText; set => SetProperty(ref _roundsText, value); }
    private string _maxTokensText = "1000";
    public string MaxTokensText { get => _maxTokensText; set => SetProperty(ref _maxTokensText, value); }
    private string _timeoutText = "300";
    public string TimeoutText { get => _timeoutText; set => SetProperty(ref _timeoutText, value); }

    private string _statusText = "选择档位与语料后点「开始」";
    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }
    private IBrush _statusBrush = StatusNormal;
    public IBrush StatusBrush { get => _statusBrush; private set => SetProperty(ref _statusBrush, value); }

    private bool _isRunning;
    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetProperty(ref _isRunning, value))
            {
                Raise(nameof(CanStart));
                Raise(nameof(CanStop));
                Raise(nameof(StartHint));
                if (value)
                {
                    _runStartedAt = DateTime.Now;
                    _elapsedTimer.Start();
                    UpdateElapsed();
                }
                else
                {
                    _elapsedTimer.Stop();
                    UpdateElapsed();
                }
                RefreshModeState();
            }
        }
    }

    private bool _isInvalid;
    public bool IsInvalid
    {
        get => _isInvalid;
        private set
        {
            if (SetProperty(ref _isInvalid, value))
            {
                Raise(nameof(CanStart));
                Raise(nameof(WindowTitle));
                Raise(nameof(StartHint));
                RefreshModeState();
            }
        }
    }

    private string _invalidReason = "";
    public string InvalidReason { get => _invalidReason; private set => SetProperty(ref _invalidReason, value); }

    private string _curveTitle = "逐段 decode 速度";
    public string CurveTitle { get => _curveTitle; private set => SetProperty(ref _curveTitle, value); }
    private string _curveTitleTooltip = "选中结果行后显示逐段 decode 读数；" + CurveHintSuffix;
    public string CurveTitleTooltip { get => _curveTitleTooltip; private set => SetProperty(ref _curveTitleTooltip, value); }
    private string _curveEmptyLabel = CurveEmptyLabel;
    public string CurveEmptyLabelText { get => _curveEmptyLabel; private set => SetProperty(ref _curveEmptyLabel, value); }
    private string _legendText = "";
    public string LegendText { get => _legendText; private set => SetProperty(ref _legendText, value); }
    private IBrush _legendBrush = StatusNormal;
    public IBrush LegendBrush { get => _legendBrush; private set => SetProperty(ref _legendBrush, value); }
    private bool _isTrend;
    public bool IsTrend
    {
        get => _isTrend;
        private set
        {
            if (SetProperty(ref _isTrend, value))
            {
                Raise(nameof(TrendButtonText));
                Raise(nameof(ChartPoints));
            }
        }
    }
    public string TrendButtonText => IsTrend ? "看逐段曲线" : "看历史趋势";

    /// <summary>曲线/趋势共用一个 LineChart：两条序列共用同一份 ItemsSource，X 分类天然对齐。</summary>
    public System.Collections.IEnumerable ChartPoints => IsTrend ? TrendPoints : CurvePoints;
    public string RunInfoText => _runId > 0
        ? $"引擎会话 #{_runId} · {_plan.EngineDisplay} · {Path.GetFileNameWithoutExtension(_plan.ModelPath)}"
        : $"未启动 · {_plan.EngineDisplay} · {Path.GetFileNameWithoutExtension(_plan.ModelPath)}";

    /// <summary>预览 VM（无会话）用同一把尺子判是否还是同一份配置：换个模型就要重建。</summary>
    public string PlanKey => _runId + "|" + _plan.LaunchFingerprint;

    private bool _hasRows;
    public bool HasRows { get => _hasRows; private set => SetProperty(ref _hasRows, value); }
    private string _resultCountText = "0 个场景";
    public string ResultCountText { get => _resultCountText; private set => SetProperty(ref _resultCountText, value); }
    private bool _hasLogs;
    public bool HasLogs { get => _hasLogs; private set => SetProperty(ref _hasLogs, value); }
    private string _logCountText = "0 条";
    public string LogCountText { get => _logCountText; private set => SetProperty(ref _logCountText, value); }
    private string _selectedRowDetails = "选中一条结果后显示完整指标";
    public string SelectedRowDetails { get => _selectedRowDetails; private set => SetProperty(ref _selectedRowDetails, value); }


    /// <summary>头条数字：本轮最佳 decode 中位与最低首字中位（失败/取消行不计）。</summary>
    private double _bestDecode = -1;
    private double _minTtft = -1;
    private string _headlineDecodeValue = "—";
    private string _headlineDecodeScene = "跑完一个场景后显示";
    private string _headlineTtftValue = "—";
    private string _headlineTtftScene = "跑完一个场景后显示";
    public string HeadlineDecodeValue { get => _headlineDecodeValue; private set => SetProperty(ref _headlineDecodeValue, value); }
    public string HeadlineDecodeScene { get => _headlineDecodeScene; private set => SetProperty(ref _headlineDecodeScene, value); }
    public string HeadlineTtftValue { get => _headlineTtftValue; private set => SetProperty(ref _headlineTtftValue, value); }
    public string HeadlineTtftScene { get => _headlineTtftScene; private set => SetProperty(ref _headlineTtftScene, value); }

    /// <summary>没有会话时 VM 仍可建（展示完整面板），但「开始测速」不可用 —— 先启动模型。</summary>
    public bool CanStart => _runId > 0 && !IsRunning && !IsInvalid;
    public bool CanStop => IsRunning;
    public string WindowTitle => "测速 — " + _plan.EngineDisplay + " · " + Path.GetFileNameWithoutExtension(_plan.ModelPath)
        + (IsInvalid ? "（会话已失效）" : "");

    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand OpenHistoryCommand { get; }
    public ICommand ToggleTrendCommand { get; }
    public ICommand ToggleOptionsCommand { get; }
    public ICommand ToggleLogCommand { get; }

    private bool _isOptionsOpen;
    public bool IsOptionsOpen
    {
        get => _isOptionsOpen;
        set { if (SetProperty(ref _isOptionsOpen, value)) Raise(nameof(OptionsToggleText)); }
    }
    public string OptionsToggleText => IsOptionsOpen ? "收起配置" : "调整配置";

    private bool _isLogOpen;
    public bool IsLogOpen
    {
        get => _isLogOpen;
        set { if (SetProperty(ref _isLogOpen, value)) Raise(nameof(LogToggleText)); }
    }
    public string LogToggleText => IsLogOpen ? "收起执行日志" : "执行日志";

    private string _planSummaryText = "";
    public string PlanSummaryText { get => _planSummaryText; private set => SetProperty(ref _planSummaryText, value); }
    private string _planLevelLabel = "标准测";
    public string PlanLevelLabel { get => _planLevelLabel; private set => SetProperty(ref _planLevelLabel, value); }

    public bool ShowEmptyState => !HasRows && !IsRunning;
    public bool ShowResultsState => HasRows || IsRunning;
    public string EmptyTitle => IsInvalid ? "测速会话已失效。"
        : _runId <= 0 ? "先启动服务，再开始测速。"
        : _hasAttemptedRun ? "本轮尚未产出结果。" : "可以开始测速。";
    public string EmptyDescription => IsInvalid ? InvalidReason
        : _runId <= 0 ? $"当前预设是「{PlanLevelLabel}」。服务就绪后，这里会生成逐场景结果与逐段速度曲线。"
        : _hasAttemptedRun ? "本轮测速已结束，但没有可展示的场景结果；调整配置后可重试。"
        : $"当前预设是「{PlanLevelLabel}」。点右上「开始测速」，这里会生成逐场景结果与逐段速度曲线。";
    public string EmptyStatusLabel => IsInvalid ? "会话已失效"
        : _runId <= 0 ? "未启动服务"
        : _hasAttemptedRun ? "无结果" : "服务已就绪";
    public string EmptyHintTail => "· 耗时预期：" + LevelExpectedSummary(Level);
    public string EmptyMessageText => IsRunning ? "测速进行中 · 正在等待第一个场景完成…"
        : _hasAttemptedRun ? "本轮没有产出结果" : "尚未开始测速";

    private static string LevelExpectedSummary(BenchLevel level) => level switch
    {
        BenchLevel.Fast => "快测约 1 分钟",
        BenchLevel.Standard => "标准测约 5–10 分钟",
        _ => "全面测 30 分钟以上",
    };

    public string StartHint
    {
        get
        {
            if (IsRunning) return "测速进行中，可点「停止」取消";
            if (IsInvalid) return InvalidReason;
            if (_runId <= 0) return "先启动服务，再开始测速";
            if (!_launch.IsRunning) return $"引擎会话 #{_runId} 已停止";
            if (Level != BenchLevel.Fast)
            {
                var corpora = (UseCount ? 1 : 0) + (UseRandom ? 1 : 0) + (UseProse ? 1 : 0) +
                              (UseCustom && CanEditCustom ? 1 : 0);
                var ladder = (Use128 ? 1 : 0) + (Use4K ? 1 : 0) + (Use16K ? 1 : 0) + (Use64K ? 1 : 0);
                if (corpora == 0 && ladder == 0) return "至少勾选一个语料或长度阶梯";
            }
            return "按当前配置开始测速";
        }
    }

    public BenchRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (ReferenceEquals(_selectedRow, value)) return;
            _selectedRow = value;
            Raise();
            ApplySelectedRow(value);
        }
    }

    private string _tableFooterHint = "选择一行查看逐段速度";
    public string TableFooterHint { get => _tableFooterHint; private set => SetProperty(ref _tableFooterHint, value); }
    private string _rowsSummaryText = "0 行";
    public string RowsSummaryText { get => _rowsSummaryText; private set => SetProperty(ref _rowsSummaryText, value); }
    private string _completedBadgeText = "";
    public string CompletedBadgeText { get => _completedBadgeText; private set => SetProperty(ref _completedBadgeText, value); }
    public bool HasCompletedBadge => Rows.Count > 0;
    private string _completedCountValue = "—";
    public string CompletedCountValue { get => _completedCountValue; private set => SetProperty(ref _completedCountValue, value); }
    private string _completedSummaryText = "尚未产生结果";
    public string CompletedSummaryText { get => _completedSummaryText; private set => SetProperty(ref _completedSummaryText, value); }
    // #33 白话摘要：首字等待、回答速度、是否正常；原始 P95/ITL/TPOT 收在可展开区。
    private string _plainSummaryHeadline = "尚未产生结果";
    public string PlainSummaryHeadline { get => _plainSummaryHeadline; private set => SetProperty(ref _plainSummaryHeadline, value); }
    private string _plainSummaryDetail = string.Empty;
    public string PlainSummaryDetail { get => _plainSummaryDetail; private set => SetProperty(ref _plainSummaryDetail, value); }
    private string _plainSummaryTtft = "—";
    public string PlainSummaryTtft { get => _plainSummaryTtft; private set => SetProperty(ref _plainSummaryTtft, value); }
    private string _plainSummarySpeed = "—";
    public string PlainSummarySpeed { get => _plainSummarySpeed; private set => SetProperty(ref _plainSummarySpeed, value); }
    private string _rawSummaryText = string.Empty;
    public string RawSummaryText { get => _rawSummaryText; private set => SetProperty(ref _rawSummaryText, value); }
    private bool _isRawSummaryOpen;
    public bool IsRawSummaryOpen { get => _isRawSummaryOpen; set => SetProperty(ref _isRawSummaryOpen, value); }
    private string _elapsedText = "00:00";
    public string ElapsedText { get => _elapsedText; private set => SetProperty(ref _elapsedText, value); }

    private string _detailSubtitle = "选择结果行查看逐段速度";
    public string DetailSubtitle { get => _detailSubtitle; private set => SetProperty(ref _detailSubtitle, value); }
    private string _detailDecodeMedian = "—";
    public string DetailDecodeMedian { get => _detailDecodeMedian; private set => SetProperty(ref _detailDecodeMedian, value); }
    private string _detailPeakDecode = "—";
    public string DetailPeakDecode { get => _detailPeakDecode; private set => SetProperty(ref _detailPeakDecode, value); }
    private string _detailTtft = "—";
    public string DetailTtft { get => _detailTtft; private set => SetProperty(ref _detailTtft, value); }
    private string _detailAcceptance = "—";
    public string DetailAcceptance { get => _detailAcceptance; private set => SetProperty(ref _detailAcceptance, value); }
    private string _detailFooterText = "";
    public string DetailFooterText { get => _detailFooterText; private set => SetProperty(ref _detailFooterText, value); }

    // ---------- 档位与选项 ----------
    private void SetLevel(BenchLevel level)
    {
        if (IsInvalid || IsRunning) return;
        Level = level;
    }

    private void UpdateLevelEnable()
    {
        var std = Level is BenchLevel.Standard or BenchLevel.Full;
        CanEditStd = std;
        CanEditFull = Level == BenchLevel.Full;
        if (!std)
        {
            UseCustom = false;
            UseLongRun = false;   // 长稳只挂标准测/全面测
            UseSuite = false;     // 题集同理（快测不加挂，否则一脚踩进十几分钟）
            Use128 = Use4K = Use16K = Use64K = false;
        }
        if (!CanEditFull)
            UseCc2 = UseCc4 = UseCc8 = UseReuse = UsePaging = false;
        CanEditCustom = CanEditStd && !string.IsNullOrWhiteSpace(_benchCfg.Prompt);
    }

    private BenchOptions CollectOptions()
    {
        var o = new BenchOptions
        {
            Level = Level,
            Rounds = ParseInt(RoundsText, _benchCfg.Rounds, 1, 10),
            MaxTokens = ParseInt(MaxTokensText, _benchCfg.MaxTokens, 1, 1_000_000),
            TimeoutSeconds = ParseInt(TimeoutText, _benchCfg.TimeoutSeconds, 1, 3600),
            ReasoningEffort = string.IsNullOrWhiteSpace(_benchCfg.ReasoningEffort) ? "" : _benchCfg.ReasoningEffort,
            SendStreamOptions = _plan.Capabilities.SupportsStreamUsage,
            KvPoolTokens = 16384,
            EngineDisplay = _plan.EngineDisplay,
            ModelDisplay = _plan.ModelDisplay,
            RequestModel = _benchCfg.Model ?? "",
            ParameterTier = _plan.ParameterTier,
            AppRoot = _stateRoot,
            HistoryRuns = _benchCfg.HistoryRuns,
            CustomPrompt = _benchCfg.Prompt ?? "",
            ShortOut = UseShort,
            ReuseTest = UseReuse,
            PagingTest = UsePaging,
            ColdRun = _coldPending,
            LongRun = UseLongRun,
            LongRunMinutes = ParseInt(LongRunMinutesText, 5, 1, 30),
            SensorProbe = _sensorProbe,
            UseSuite = UseSuite,
        };
        if (o.UseSuite) o.Suite = BenchSuite.Load(_appRoot);   // 每次开跑重读：题面一改，指纹跟着变

        var snap = _launch.Output.Snapshot();
        if (snap.RunId == _runId && snap.KvCapacity is int kv) o.KvPoolTokens = kv;

        if (Level == BenchLevel.Fast)
        {
            // Fast 固定一条数数字场景，选项面板里的语料/阶梯都不参与（Core BuildScenarios 亦如此）。
        }
        else
        {
            if (UseCount) o.Corpora.Add(BenchCorpus.Counting);
            if (UseRandom) o.Corpora.Add(BenchCorpus.RandomDigits);
            if (UseProse) o.Corpora.Add(BenchCorpus.Prose);
            if (UseCustom && CanEditCustom) o.Corpora.Add(BenchCorpus.Custom);
            if (Use128) o.LadderTokens.Add(128);
            if (Use4K) o.LadderTokens.Add(4096);
            if (Use16K) o.LadderTokens.Add(16384);
            if (Use64K) o.LadderTokens.Add(65536);
            if (UseCc2) o.Concurrency.Add(2);
            if (UseCc4) o.Concurrency.Add(4);
            if (UseCc8) o.Concurrency.Add(8);
        }

        o.HistoryFingerprint = BenchmarkRunner.RunFingerprint(_plan.LaunchFingerprint, o);
        return o;
    }

    private static int ParseInt(string text, int fallback, int min, int max)
        => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)
            ? Math.Clamp(v, min, max) : fallback;

    // ---------- 运行链 ----------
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
        if (_runId <= 0)
        {
            reason = "还没有运行中的引擎会话，先启动服务再测速";
            return false;
        }
        var current = _launch.CurrentRunId;
        if (current != _runId)
        {
            reason = $"当前引擎会话已切换（本窗 #{_runId}，当前 #{current}）";
            return false;
        }
        if (!_launch.IsRunning)
        {
            reason = $"引擎会话 #{_runId} 已停止";
            return false;
        }
        reason = "";
        return true;
    }

    private async Task StartAsync()
    {
        if (!CanStartRun(out var reason))
        {
            ExplainCannotRun(reason);
            return;
        }
        if (_plan.Endpoint is not { } endpoint)
        {
            await ShowDialogAsync("无法测速", "启动计划里没有 --host/--port 端点。").ConfigureAwait(true);
            return;
        }

        var opt = CollectOptions();
        if (Level != BenchLevel.Fast && opt.Corpora.Count == 0 && opt.LadderTokens.Count == 0)
        {
            await ShowDialogAsync("没有可跑的场景", "至少勾一个语料或长度阶梯。").ConfigureAwait(true);
            return;
        }

        _audit?.Invoke("bench.requested",
            $"level={Level}; corpora={opt.Corpora.Count}; ladders={opt.LadderTokens.Count}; rounds={opt.Rounds}", "Info");

        UiPost(() =>
        {
            if (_closing) return;
            Rows.Clear();
            RefreshResultState();
            CurvePoints.Clear();
            TrendPoints.Clear();
            Logs.Clear();
            _logLineCount = 0;
            RefreshLogState();
            SelectedRow = null;
            _bestDecode = -1;
            _minTtft = -1;
            HeadlineDecodeValue = "—";
            HeadlineDecodeScene = "跑完一个场景后显示";
            HeadlineTtftValue = "—";
            HeadlineTtftScene = "跑完一个场景后显示";
            _trendRaw = null;
            IsTrend = false;
            CurveTitle = "逐段 decode 速度";
            CurveTitleTooltip = "选中结果行后显示逐段 decode 读数；" + CurveHintSuffix;
            LegendText = "";
            CurveEmptyLabelText = CurveEmptyLabel;
            _hasAttemptedRun = true;
            _stopRequested = false;
            IsRunning = true;
            SetStatus("正在等待服务就绪…", StatusNormal);
        });

        BenchmarkRunner? runner = null;
        CancellationTokenSource? readyCts = null;
        try
        {
            readyCts = new CancellationTokenSource();
            lock (_sessionGate) _readyCts = readyCts;
            var probe = await WaitForServiceReadyAsync(endpoint, _plan.ApiKey, readyCts.Token)
                .ConfigureAwait(true);
            if (probe is null)
            {
                if (!IsInvalid && !readyCts.IsCancellationRequested)
                    await ShowDialogAsync("服务未就绪，未开始测速", "服务在 120 秒内没有就绪。").ConfigureAwait(true);
                return;
            }
            if (readyCts.IsCancellationRequested || !CanStartRun(out reason))
            {
                if (!string.IsNullOrEmpty(reason)) ExplainCannotRun(reason);
                return;
            }

            var model = string.IsNullOrWhiteSpace(_benchCfg.Model) ? probe.ModelId ?? "" : _benchCfg.Model;
            runner = new BenchmarkRunner(_svc, endpoint, model, _plan.ApiKey);
            runner.LogLine += OnRunnerLog;
            runner.ScenarioDone += OnScenarioDone;
            runner.AllDone += OnAllDone;
            lock (_sessionGate)
            {
                if (_invalid) { runner.Stop(); return; }
                _runner = runner;
            }
            UiPost(() => SetStatus("测速进行中…（每完成一个场景写一行）", StatusNormal));
            await Task.Run(() => runner.Run(opt)).ConfigureAwait(true);
            _coldPending = false;   // 首跑已执行（哪怕整轮失败也会写行），之后的运行按「热」记
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
        catch (Exception ex)
        {
            UiPost(() =>
            {
                if (_closing) return;
                AppendLog("[异常] " + ex.Message);
                SetStatus("测速异常：" + ex.Message, StatusError);
            });
        }
        finally
        {
            lock (_sessionGate)
            {
                if (ReferenceEquals(_readyCts, readyCts)) _readyCts = null;
                if (ReferenceEquals(_runner, runner)) _runner = null;
            }
            readyCts?.Dispose();
            UiPost(() =>
            {
                if (_closing || IsInvalid) return;
                if (!_allDoneReceived)
                {
                    IsRunning = false;
                    if (string.IsNullOrEmpty(StatusText) || StatusText == "测速进行中…（每完成一个场景写一行）" ||
                        StatusText.StartsWith("正在停止", StringComparison.Ordinal) ||
                        StatusText.StartsWith("正在等待服务就绪", StringComparison.Ordinal))
                    {
                        var end = StatusText.StartsWith("正在等待服务就绪", StringComparison.Ordinal)
                            ? "未开始测速（服务未就绪）"
                            : _stopRequested ? "测速已停止" : "测速已结束（未收到完成事件）";
                        SetStatus(end, StatusWarnBrush);
                    }
                }
            });
        }
    }

    private async Task<BenchProbeResult?> WaitForServiceReadyAsync(
        EngineEndpoint endpoint, string? apiKey, CancellationToken token)
    {
        for (var i = 0; i < ReadyWaitSeconds; i++)
        {
            if (token.IsCancellationRequested) return null;
            BenchProbeResult probe;
            try
            {
                // 回 UI 线程：下面可能弹窗（Arc 弹窗只能在 UI 线程建）
                probe = await _svc.ProbeReadyAsync(endpoint, apiKey, token).ConfigureAwait(true);
            }
            catch (OperationCanceledException) { return null; }
            if (probe.Ready) return probe;
            if (probe.Permanent)
            {
                await ShowDialogAsync("服务未就绪，未开始测速", probe.Reason).ConfigureAwait(true);
                return null;
            }
            try { await Task.Delay(ReadyPollMs, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return null; }
        }
        return null;
    }

    private void Stop()
    {
        lock (_sessionGate)
        {
            if (_invalid)
            {
                UiPost(() => SetStatus("本测速会话已失效：" + _invalidReason, StatusError));
                return;
            }
        }
        _stopRequested = true;
        CancelActiveWork();
        _audit?.Invoke("bench.stop_requested", "active benchmark cancelled; completed scenarios retained", "Info");
        UiPost(() => SetStatus("正在停止（当前请求收尾后结束）…", StatusWarnBrush));
    }

    private void OnRunnerLog(string line)
        => UiPost(() =>
        {
            if (_closing) return;
            AppendLog(line);
        });

    private void OnScenarioDone(BenchScenarioResult result)
        => UiPost(() =>
        {
            if (_closing) return;
            Rows.Add(BenchRow.FromResult(result));
            TrackHeadline(result);
            if (SelectedRow is null) SelectedRow = Rows[0];
            RefreshResultState();
        });

    private void OnAllDone(IReadOnlyList<BenchScenarioResult> results)
        => UiPost(() =>
        {
            if (_closing) return;
            _allDoneReceived = true;
            if (IsInvalid)
            {
                _audit?.Invoke("bench.completed", "invalid=true; valid=0; failed=0; cancelled=0", "Warn");
                IsRunning = false;
                return;
            }
            var ok = results.Count(r => !r.Failed && !r.Cancelled);
            var fail = results.Count(r => r.Failed);
            _audit?.Invoke("bench.completed",
                $"level={Level}; valid={ok}; failed={fail}; cancelled={results.Count(r => r.Cancelled)}",
                fail > 0 ? "Warn" : "Info");
            IsRunning = false;
            SetStatus($"结束：{ok} 个场景有效" + (fail > 0 ? $" · {fail} 个失败" : ""),
                fail > 0 ? StatusError : StatusOk);
            RefreshResultState();
            _notifications.Show("测速结束", $"「{_plan.ModelDisplay}」{ok} 个场景有效"
                + (fail > 0 ? $"，{fail} 个失败" : ""));
        });

    private void ExplainCannotRun(string reason)
    {
        UiPost(() =>
        {
            if (_closing) return;
            SetStatus((IsInvalid ? "本测速会话已失效：" : "无法开始测速：") + reason, StatusError);
            AppendLog("[不可开始] " + reason);
        });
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
        catch (InvalidOperationException) { }
        runner?.Stop();
    }

    // ---------- RunId 自失效 ----------
    private void OnRunChanged(ActiveRun run)
        => UiPost(() =>
        {
            if (_closing || _disposed) return;
            if (run.RunId != _runId)
                Invalidate($"当前引擎会话已切换（本窗 #{_runId}，当前 #{run.RunId}）");
            else if (run.State is RunState.Stopped or RunState.Failed)
                Invalidate($"引擎会话 #{_runId} 已停止");
        });

    private void Invalidate(string reason)
    {
        var text = string.IsNullOrWhiteSpace(reason) ? "对应引擎会话已结束或切换。" : reason.Trim();
        lock (_sessionGate)
        {
            if (_invalid) return;
            _invalid = true;
            _invalidReason = text;
        }
        CancelActiveWork();
        UiPost(() =>
        {
            if (_closing) return;
            IsInvalid = true;
            InvalidReason = text;
            IsRunning = false;
            SetStatus("本测速会话已失效：" + text, StatusError);
            AppendLog("[失效] " + text);
        });
    }

    /// <summary>EM-01：测速页不再自己关窗；停止引擎 / 退出主窗前由主窗问这一句。</summary>
    internal Task<bool> ConfirmCloseAsync()
    {
        if (!IsRunning) return Task.FromResult(true);
        return _dialogs.ConfirmAsync(_dialogOwner!, "测速运行中", "测速还在跑，继续将停止它。继续？",
            "继续", "取消");
    }

    // ---------- 选中 / 曲线 / 趋势 ----------
    private void ApplySelectedRow(BenchRow? row)
    {
        if (row is null)
        {
            _trendRaw = null;
            IsTrend = false;
            TrendButtonTextChanged();
            CurvePoints.Clear();
            CurveTitle = "逐段 decode 速度";
            CurveTitleTooltip = "选中结果行后显示逐段 decode 读数；" + CurveHintSuffix;
            LegendText = "";
            CurveEmptyLabelText = CurveEmptyLabel;
            DetailSubtitle = "选择结果行查看逐段速度";
            DetailDecodeMedian = DetailPeakDecode = DetailTtft = DetailAcceptance = "—";
            DetailFooterText = "";
            TableFooterHint = "选择一行查看逐段速度";
            return;
        }
        SelectedRowDetails = $"完整指标 · 首字 {row.TtftMed} ms · prefill {row.PrefillMed} tok/s" +
                             $" · decode 中位 {row.DecodeMed} / 最优 {row.DecodeBest} / P95 {row.DecodeP95} / 均值±σ {row.DecodeMean}±{row.DecodeStd} tok/s" +
                             $" · ITL {row.ItlP50}/{row.ItlP95} ms · TPOT {row.Tpot} ms · E2E {row.E2e} ms" +
                             $" · 投机接受 {row.SpecAccepted} · cache {row.CachePct} · {row.ColdStart} · {row.MatrixSnapshot}"
                             + DescribeComparison(row);
        _trendRaw = null;
        IsTrend = false;
        TrendButtonTextChanged();
        UpdateDetailStats(row);
        TableFooterHint = $"选中「{row.DisplayLabel}」查看逐段速度";
        BuildCurve(row);
    }

    private void UpdateDetailStats(BenchRow row)
    {
        DetailSubtitle = row.DisplayLabel + (row.Rounds != "-" ? $" · {row.Rounds} 轮中位" : "");
        DetailDecodeMedian = row.DecodeMed;
        DetailPeakDecode = row.Curve.Count > 0
            ? row.Curve.Max(p => p.TokS).ToString("N1", CultureInfo.InvariantCulture)
            : row.DecodeBest;
        DetailTtft = row.TtftMed;
        DetailAcceptance = string.IsNullOrWhiteSpace(row.SpecAccepted) || row.SpecAccepted == "-"
            ? "—" : row.SpecAccepted;
        DetailFooterText = $"Prefill {row.PrefillMed} tok/s · 输出 {row.OutTok} token";
    }

    private void TrackHeadline(BenchScenarioResult r)
    {
        if (r.Failed || r.Cancelled) return;
        if (r.DecodeMed >= 0 && r.DecodeMed > _bestDecode)
        {
            _bestDecode = r.DecodeMed;
            HeadlineDecodeValue = r.DecodeMed.ToString("N1", CultureInfo.InvariantCulture);
            HeadlineDecodeScene = r.Name;
        }
        if (r.TtftMed >= 0 && (_minTtft < 0 || r.TtftMed < _minTtft))
        {
            _minTtft = r.TtftMed;
            HeadlineTtftValue = r.TtftMed.ToString("N0", CultureInfo.InvariantCulture);
            HeadlineTtftScene = r.Name;
        }
    }

    /// <summary>BO-05 最小版：本行与历史里同场景的上一次运行逐字段对比（矩阵快照列）；
    /// 指纹不同就显式写「不可直接比」，不静默并排。</summary>
    private string DescribeComparison(BenchRow row)
    {
        if (string.IsNullOrEmpty(row.Stamp)) return "";
        var prev = BenchHistoryStore.PreviousRun(HistoryPath, _plan.EngineDisplay, _plan.ModelDisplay,
            row.Scene, row.Stamp);
        if (prev is not { } p) return "\n对比：历史里没有同场景的上一次运行";
        var head = "对比上次 " + (p.Stamp.Length >= 16 ? p.Stamp[..16] : p.Stamp);
        if (p.Fingerprint != row.HistoryFingerprint) head += "：⚠ 运行指纹不同，不可直接比";
        if (p.Snapshot.Length == 0) return "\n" + head + " · 上次行是旧版本，没有矩阵快照";
        var diffs = BenchHistoryStore.DiffMatrixSnapshot(p.Snapshot, row.MatrixSnapshot);
        return "\n" + head + " · " + (diffs.Count == 0 ? "参数一致（同一矩阵）" : string.Join("；", diffs));
    }

    private void BuildCurve(BenchRow row)
    {
        CurvePoints.Clear();
        var curve = row.Curve;
        if (curve is null || curve.Count == 0)
        {
            CurveTitle = CurveTitlePrefix + row.Scene;
            CurveTitleTooltip = CurveTitle + "（" + CurveHintSuffix + "）";
            CurveEmptyLabelText = "该场景没有足够的逐段样本（完成不足 50 token 或样本 < 4）";
            LegendText = "";
            return;
        }
        var average = curve.Average(p => p.TokS);
        foreach (var p in curve)
            CurvePoints.Add(new BenchChartPoint($"{p.AtTok:N0} tok", p.TokS, average));
        CurveTitle = CurveTitlePrefix + row.Scene;
        CurveTitleTooltip = CurveTitle + "（" + CurveHintSuffix + "）";
        CurveEmptyLabelText = CurveEmptyLabel;
        LegendText = $"均值 {average:N0}";
        LegendBrush = StatusNormal;
    }

    private void ToggleTrend()
    {
        if (_closing) return;
        var row = SelectedRow;
        if (row is null)
        {
            SetStatus("请先选中一条结果行，再看历史趋势", StatusWarnBrush);
            return;
        }
        if (IsTrend)
        {
            IsTrend = false;
            TrendButtonTextChanged();
            BuildCurve(row);
            SetStatus("已切回逐段 decode 曲线", StatusNormal);
            return;
        }
        var pts = LoadTrend(row.Scene, row.HistoryFingerprint, row.Source);
        if (pts.Count < 2)
        {
            // 点数不足只改状态栏，绝不切视图 —— 否则用户会以为趋势真的只有一条线。
            SetStatus($"「{row.Scene}」同运行指纹/读数来源历史里只有 {pts.Count} 次运行，至少 2 次才画得出趋势" +
                      "（旧 17/19 列行没有完整口径，不混入）", StatusWarnBrush);
            return;
        }
        _trendRaw = pts;
        var avg = pts.Average(p => p.TokS);
        TrendPoints.Clear();
        for (var i = 0; i < pts.Count; i++)
        {
            var label = i == 0 || i == pts.Count - 1 ? pts[i].At.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)
                : "#" + (i + 1).ToString(CultureInfo.InvariantCulture);
            TrendPoints.Add(new BenchChartPoint(label, pts[i].TokS, avg));
        }
        var last = pts[^1].TokS;
        var prev = pts[^2].TokS;
        var diff = last - prev;
        var pct = prev == 0 ? 0 : diff / Math.Abs(prev) * 100;
        var sign = diff >= 0 ? "+" : "";
        IsTrend = true;
        TrendButtonTextChanged();
        CurveTitle = $"历史趋势 — {row.Scene}（{pts.Count} 次）";
        CurveTitleTooltip = CurveTitle + $"（{row.HistoryFingerprint} · {row.Source} · decode 中位 tok/s，x 轴为第几次运行）";
        CurveEmptyLabelText = "历史趋势没有可画的读数";
        LegendText = $"均值 {avg:N0} · 最新 {last:N0} tok/s（较上次 {sign}{diff:N0} / {sign}{pct:N1}%）";
        LegendBrush = diff >= 0 ? StatusOk : StatusError;
        SetStatus($"历史趋势：{pts.Count} 次运行，最早 {pts[0].At:MM-dd HH:mm}", StatusNormal);
    }

    private void TrendButtonTextChanged() => Raise(nameof(TrendButtonText));

    private string HistoryPath => Path.Combine(_stateRoot, "bench-history.csv");

    private List<(DateTime At, double TokS)> LoadTrend(string scenario, string fingerprint, string source)
        => BenchHistoryStore.ReadTrend(HistoryPath, _plan.EngineDisplay, _plan.ModelDisplay,
                scenario, fingerprint, source)
            .Select(p => (p.At, p.DecodeMedian))
            .ToList();

    private async Task OpenHistoryAsync()
    {
        var path = HistoryPath;
        if (!File.Exists(path))
        {
            await ShowDialogAsync("bench-history.csv", $"还没有历史记录（跑一次测速后生成）：\n{path}").ConfigureAwait(true);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            await ShowDialogAsync("打开 CSV 失败", ex.Message).ConfigureAwait(true);
        }
    }

    private Task ShowDialogAsync(string title, string body)
    {
        try
        {
            return _dialogs.ShowAsync(_dialogOwner!, title, body, "",
                new DialogAction("知道了", "ok", ButtonVariant.Primary));
        }
        catch (ObjectDisposedException) { return Task.CompletedTask; }
        catch (InvalidOperationException) { return Task.CompletedTask; }
    }

    private void AppendLog(string line)
    {
        Logs.Add(new BenchLogEntry(line, SemanticBrushes.Log(LogClassify.ClassifyLevel(line))));
        _logLineCount++;
        if (_logLineCount >= MaxLogLines)
        {
            for (var i = 0; i < LogTrimChunk && Logs.Count > 0; i++) Logs.RemoveAt(0);
            _logLineCount = Logs.Count;
        }
        RefreshLogState();
    }

    private void RefreshResultState()
    {
        HasRows = Rows.Count > 0;
        ResultCountText = $"{Rows.Count} 个场景";
        var ok = Rows.Count(r => !r.Failed && !r.Cancelled);
        var fail = Rows.Count(r => r.Failed);
        var cancelled = Rows.Count(r => r.Cancelled);
        RowsSummaryText = Rows.Count == 0
            ? "0 行"
            : $"{Rows.Count} 行 · 成功 {ok}"
              + (fail > 0 ? $" · 失败 {fail}" : "")
              + (cancelled > 0 ? $" · 取消 {cancelled}" : "");
        CompletedBadgeText = Rows.Count == 0 ? string.Empty
            : fail > 0 ? $"失败 {fail}"
            : cancelled > 0 ? $"取消 {cancelled}" : "全部有效";
        CompletedCountValue = Rows.Count == 0 ? "—" : Rows.Count.ToString(CultureInfo.InvariantCulture);
        Raise(nameof(HasCompletedBadge));
        UpdateCompletedSummary();
        TableFooterHint = SelectedRow is null ? "选择一行查看逐段速度" : $"选中「{SelectedRow.DisplayLabel}」查看逐段速度";
        RefreshModeState();
    }

    private void RefreshModeState()
    {
        Raise(nameof(ShowEmptyState));
        Raise(nameof(ShowResultsState));
        Raise(nameof(EmptyTitle));
        Raise(nameof(EmptyDescription));
        Raise(nameof(EmptyStatusLabel));
        Raise(nameof(EmptyHintTail));
        Raise(nameof(EmptyMessageText));
        Raise(nameof(StartHint));
        Raise(nameof(CanStart));
        Raise(nameof(CanStop));
    }

    private void RefreshPlanSummary()
    {
        var level = Level switch
        {
            BenchLevel.Fast => "快测",
            BenchLevel.Standard => "标准测",
            _ => "全面测",
        };
        PlanLevelLabel = level;
        var rounds = string.IsNullOrWhiteSpace(RoundsText) ? "—" : RoundsText.Trim();
        var maxTokens = string.IsNullOrWhiteSpace(MaxTokensText) ? "—" : MaxTokensText.Trim();
        var timeout = string.IsNullOrWhiteSpace(TimeoutText) ? "—" : TimeoutText.Trim();
        var corpora = (UseCount ? 1 : 0) + (UseRandom ? 1 : 0) + (UseProse ? 1 : 0) +
                      (UseCustom && CanEditCustom ? 1 : 0);
        var ladder = (Use128 ? 1 : 0) + (Use4K ? 1 : 0) + (Use16K ? 1 : 0) + (Use64K ? 1 : 0);
        var cc = (UseCc2 ? 1 : 0) + (UseCc4 ? 1 : 0) + (UseCc8 ? 1 : 0);
        var chips = new List<BenchPlanChip>();
        if (Level == BenchLevel.Fast)
        {
            chips.Add(new BenchPlanChip("快测固定场景", true));
            PlanSummaryText = $"快测固定场景 · {rounds} 轮 / 场景 · max {maxTokens} token · 超时 {timeout}s";
        }
        else
        {
            chips.Add(new BenchPlanChip($"{corpora} 个语料", corpora > 0));
            chips.Add(new BenchPlanChip($"{ladder} 个长度档"));
            if (Level == BenchLevel.Full && cc > 0) chips.Add(new BenchPlanChip($"{cc} 个并发档"));
            var parts = new List<string> { $"{corpora} 个语料", $"{ladder} 个长度档" };
            if (Level == BenchLevel.Full) parts.Add($"{cc} 个并发档");
            parts.Add($"{rounds} 轮 / 场景");
            parts.Add($"max {maxTokens} token");
            parts.Add($"超时 {timeout}s");
            PlanSummaryText = string.Join(" · ", parts);
        }
        chips.Add(new BenchPlanChip($"{rounds} 轮 / 场景"));
        chips.Add(new BenchPlanChip($"max {maxTokens} token"));
        chips.Add(new BenchPlanChip($"超时 {timeout}s"));
        PlanChips.Clear();
        foreach (var chip in chips) PlanChips.Add(chip);
        RefreshModeState();
    }

    private void OnBenchPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Level) or nameof(UseCount) or nameof(UseRandom) or nameof(UseProse)
            or nameof(UseCustom) or nameof(Use128) or nameof(Use4K) or nameof(Use16K) or nameof(Use64K)
            or nameof(UseCc2) or nameof(UseCc4) or nameof(UseCc8) or nameof(RoundsText)
            or nameof(MaxTokensText) or nameof(TimeoutText) or nameof(CanEditStd) or nameof(CanEditFull)
            or nameof(CanEditCustom))
            RefreshPlanSummary();
    }

    private void UpdateElapsed()
    {
        if (_disposed) return;
        if (_runStartedAt != default)
        {
            var span = DateTime.Now - _runStartedAt;
            ElapsedText = $"{(int)span.TotalMinutes:00}:{span.Seconds:00}";
        }
        UpdateCompletedSummary();
    }

    private void UpdateCompletedSummary()
    {
        if (Rows.Count == 0)
        {
            CompletedSummaryText = "尚未产生结果";
            PlainSummaryHeadline = IsRunning ? "测速进行中…" : "尚未产生结果";
            PlainSummaryDetail = string.Empty;
            PlainSummaryTtft = "—";
            PlainSummarySpeed = "—";
            RawSummaryText = string.Empty;
            return;
        }
        var rounds = 0;
        foreach (var row in Rows)
            if (int.TryParse(row.Rounds, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) rounds += n;
        CompletedSummaryText = $"用时 {ElapsedText} · {rounds} 轮";

        var healthy = Rows.Where(r => !r.Failed && !r.Cancelled).ToList();
        var failed = Rows.Count(r => r.Failed);
        var cancelled = Rows.Count(r => r.Cancelled);
        var warned = healthy.Count(r => r.NoteText.Contains("⚠", StringComparison.Ordinal));
        double? minTtft = null;
        double? bestDecode = null;
        foreach (var row in healthy)
        {
            if (TryNumber(row.TtftMed, out var t) && (minTtft is null || t < minTtft)) minTtft = t;
            if (TryNumber(row.DecodeMed, out var d) && (bestDecode is null || d > bestDecode)) bestDecode = d;
        }
        PlainSummaryTtft = FormatPlainTtft(minTtft);
        PlainSummarySpeed = FormatPlainDecode(bestDecode);
        PlainSummaryHeadline = IsRunning ? "测速进行中…"
            : failed == 0 && cancelled == 0 ? (warned == 0 ? "测速完成，结果正常" : "测速完成，有提示")
            : healthy.Count == 0 ? "测速未正常完成" : "部分场景未完成";
        var parts = new List<string>();
        if (healthy.Count > 0) parts.Add($"{healthy.Count} 个场景正常");
        if (failed > 0) parts.Add($"{failed} 个失败");
        if (cancelled > 0) parts.Add($"{cancelled} 个已取消");
        if (warned > 0) parts.Add($"{warned} 条提示");
        PlainSummaryDetail = string.Join(" · ", parts);
        RawSummaryText = string.Join("\n", Rows.Select(r =>
            r.DisplayLabel + "：decode P95 " + r.DecodeP95 + " tok/s · ITL P50/P95 " + r.ItlP50 + "/" + r.ItlP95 +
            " ms · TPOT " + r.Tpot + " ms · 首字 " + r.TtftMed + " ms"));
    }

    private static bool TryNumber(string text, out double value)
        => double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value);

    internal static string FormatPlainTtft(double? milliseconds)
    {
        if (milliseconds is not { } ms) return "—";
        var word = ms < 500 ? "很快" : ms < 1500 ? "正常" : "偏慢";
        return $"首字等待 {ms / 1000.0:0.0} 秒（{word}）";
    }

    internal static string FormatPlainDecode(double? tokensPerSecond)
    {
        if (tokensPerSecond is not { } tps) return "—";
        var word = tps >= 40 ? "流畅" : tps >= 15 ? "正常" : "偏慢";
        return $"回答速度 {tps.ToString("N1", CultureInfo.InvariantCulture)} tok/s（{word}）";
    }

    public static void RunSelfTest()
    {
        Check(FormatPlainTtft(null) == "—", "ttft missing stays dash");
        Check(FormatPlainTtft(400) == "首字等待 0.4 秒（很快）", "ttft fast");
        Check(FormatPlainTtft(1200) == "首字等待 1.2 秒（正常）", "ttft normal");
        Check(FormatPlainTtft(2400) == "首字等待 2.4 秒（偏慢）", "ttft slow");
        Check(FormatPlainDecode(null) == "—", "decode missing stays dash");
        Check(FormatPlainDecode(50).Contains("流畅") && FormatPlainDecode(20).Contains("正常")
            && FormatPlainDecode(8).Contains("偏慢"), "decode buckets");
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("BenchViewModel selftest " + message);
    }

    private void RefreshLogState()
    {
        HasLogs = Logs.Count > 0;
        LogCountText = $"{Logs.Count} 条";
    }

    private void SetStatus(string text, IBrush brush)
    {
        StatusText = text;
        StatusBrush = brush;
    }

    // ---------- 线程/生命周期 ----------
    private void UiPost(Action action)
    {
        if (_closing || _disposed) return;
        try
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _closing = true;
        _elapsedTimer.Stop();
        PropertyChanged -= OnBenchPropertyChanged;
        _launch.RunChanged -= OnRunChanged;
        CancelActiveWork();
        lock (_sessionGate)
        {
            if (_runner is not null)
            {
                _runner.LogLine -= OnRunnerLog;
                _runner.ScenarioDone -= OnScenarioDone;
                _runner.AllDone -= OnAllDone;
                _runner = null;
            }
        }
    }
}
