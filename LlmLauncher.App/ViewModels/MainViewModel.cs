using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using TKCode.Arc;
using LlmLauncher.Core;
using LlmLauncher.Data;
using LlmLauncher.Dialogs;
using LlmLauncher.Services;
using LlmLauncher.Views;

namespace LlmLauncher.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

internal sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Func<object?, bool>? _canExecute;

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;

    public void Execute(object? parameter) => _execute(parameter);

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public sealed class EngineChoice
{
    public EngineChoice(string name, string display, string format, string detail)
    {
        Name = name;
        Display = display;
        Format = format;
        Detail = detail;
    }

    public string Name { get; }
    public string Display { get; }
    public string Format { get; }
    public string Detail { get; }
}

public sealed class PresetChoice
{
    public PresetChoice(string label, string tag)
    {
        Label = label;
        Tag = tag;
    }

    public string Label { get; }
    public string Tag { get; }
}

public sealed class RecentChoice
{
    public RecentChoice(string label, ICommand command)
    {
        Label = label;
        Command = command;
    }

    public string Label { get; }
    public ICommand Command { get; }
}

public sealed class ModelCard
{
    public ModelCard(string key, string title, string sub, string format, string size, string tier,
        string quant, string tip)
    {
        Key = key;
        Title = title;
        Sub = sub;
        Format = format;
        Size = size;
        Tier = tier;
        Quant = quant;
        Tip = tip;
    }

    public string Key { get; }
    public string Title { get; }
    public string Sub { get; }
    public string Format { get; }
    public string Size { get; }
    public string Tier { get; }
    public string Quant { get; }
    public string Tip { get; }
}

public sealed class LogLineVm
{
    public LogLineVm(string text, IBrush brush, EngineLogLevel level)
    {
        Text = text;
        Brush = brush;
        Level = level;
    }

    public string Text { get; }
    public IBrush Brush { get; }
    public EngineLogLevel Level { get; }
}

/// <summary>
/// 主窗 ViewModel：引擎/模型/参数档选择、启动停止、日志流与实时指标。
/// 六条不变量的落点见各方法的 <c>INV</c> 注释。
/// </summary>
public sealed class MainViewModel : ObservableObject, IDisposable, IAsyncDisposable
{
    private const int MaxUiLogLines = 2000;
    private const int LogTrimChunk = 200;
    private bool _trimmedErrors;
    private const string Dash = "—";
    private static readonly TimeSpan MetricStaleAfter = TimeSpan.FromSeconds(6);

    private readonly ConfigService _cfg;
    private readonly CatalogService _catalogService;
    private readonly ParamService _ps;
    private readonly LauncherService _launch;
    private readonly UiState _ui;
    private readonly LogFile _logFile;
    private readonly IDialogService _dialogs;
    private readonly INotificationService _notifications;
    private readonly object _disposeGate = new();
    private Task? _disposeTask;

    // EM-01：测速与监控都是主窗内页面。测速 VM 按 RunId 缓存（换会话先 Dispose）；
    // 监控 VM 单实例——主窗页面与可选的独立监控壳共用同一份采样计数。
    private BenchViewModel? _benchVm;
    private MonitorViewModel? _monitorVm;
    private MonitorWindow? _monitorWindow;

    private readonly DispatcherTimer _logTimer;
    private readonly DispatcherTimer _metricsTimer;

    private CatalogSnapshot? _catalog;
    private List<Engine> _engines = new();
    private List<Model> _models = new();
    private Engine? _selEngine;
    private Model? _selModel;
    private Param? _selParam;
    private IReadOnlyDictionary<string, string> _selectedEnv =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, string> _presetPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _presetPick = new(StringComparer.OrdinalIgnoreCase);
    private bool _presetFilling;

    private long _scanGeneration;
    private CancellationTokenSource? _refreshCts;
    private CancellationTokenSource? _probeCts;
    private int _logPending;
    private long _displayCursor;
    private long _displayStartSeq;
    private long _logFileRunId;
    private readonly object _logFileGate = new();
    private bool _stopping;
    private bool _disposed;
    private volatile bool _closing;
    private int _warnCount;
    private string _warnText = string.Empty;
    private string[] _warnLines = Array.Empty<string>();
    private RunSnapshot? _runSnapshot;
    private bool _syncingModelKey;

    public MainViewModel(
        ConfigService cfg,
        CatalogService catalogService,
        ParamService ps,
        LauncherService launch,
        UiState ui,
        LogFile logFile,
        IDialogService dialogs,
        INotificationService notifications)
    {
        _cfg = cfg;
        _catalogService = catalogService;
        _ps = ps;
        _launch = launch;
        _ui = ui;
        _logFile = logFile;
        _dialogs = dialogs;
        _notifications = notifications;

        // INV 6：80ms 日志批量、1s 指标刷新。
        _logTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(80), DispatcherPriority.Normal, OnLogTimerTick);
        _metricsTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, OnMetricsTimerTick);
        _logTimer.Start();
        _metricsTimer.Start();

        RefreshCommand = new RelayCommand(_ => RefreshAll());
        StartCommand = new RelayCommand(_ => _ = StartAsync());
        StopCommand = new RelayCommand(_ => _ = StopAsync());
        CopyCommand = new RelayCommand(_ => CopyCommandLine());
        ClearLogCommand = new RelayCommand(_ => ClearLog());
        ToggleAutoScrollCommand = new RelayCommand(_ => AutoScroll = !AutoScroll);
        OpenEnvironmentCommand = new RelayCommand(_ => _ = OpenEnvironmentAsync());
        OpenParamFileCommand = new RelayCommand(_ => _ = OpenParamFileAsync());
        OpenConfigFileCommand = new RelayCommand(_ => OpenConfigFile());
        OpenWebCommand = new RelayCommand(_ => OpenWeb());
        OpenLogsCommand = new RelayCommand(_ => OpenFolder(Path.Combine(_cfg.AppRoot, "logs")));
        OpenModelDirCommand = new RelayCommand(_ => OpenFolder(CatalogModelDir));
        OpenEngineDirCommand = new RelayCommand(_ => OpenFolder(CatalogEngineDir));
        EditDirectoriesCommand = new RelayCommand(_ => _ = EditDirectoriesAsync());
        EditElectricityCommand = new RelayCommand(_ => _ = EditElectricityAsync());
        ExportLogCommand = new RelayCommand(_ => _ = ExportLogAsync());
        ShowConfigWarningsCommand = new RelayCommand(_ => _ = ShowConfigWarningsAsync());
        NextErrorCommand = new RelayCommand(_ => NextErrorRequested?.Invoke());
        OpenMonitorWindowCommand = new RelayCommand(_ => OpenMonitorWindow());
        ToggleRailCommand = new RelayCommand(_ => IsRailExpanded = !IsRailExpanded);
        // 左侧栏的四个页签：统一一个带参数的切换命令，避免为每档各写一条。
        SwitchModeCommand = new RelayCommand(p =>
        {
            if (p is string mode) MainViewMode = mode;
        });

        // Core 事件全在后台线程触发 —— 订阅统一走 UiPost 回 UI 线程（带关闭 guard）。
        _launch.Output.LineAdded += OnOutputLineAdded;
        _launch.Output.SessionChanged += OnOutputSessionChanged;
        _launch.Exited += OnEngineExited;
        _launch.RunChanged += OnRunChanged;

        UpdateRunState();
        UpdateMetrics();
    }

    /// <summary>真正有窗口之后调用：弹窗 owner + 触发首次目录扫描。</summary>
    public void Initialize(Visual? owner)
    {
        Owner = owner;
        if (!_initialized)
        {
            _initialized = true;
            RefreshAll();
        }
    }

    private bool _initialized;
    private Visual? Owner { get; set; }

    private sealed record RunSnapshot(string Engine, string Model, string Preset, string Context, long RunId);

    // ---------- 绑定属性 ----------

    public ObservableCollection<EngineChoice> EngineChoices { get; } = new();
    public ObservableCollection<ModelCard> Cards { get; } = new();
    public ObservableCollection<PresetChoice> Presets { get; } = new();
    public ObservableCollection<RecentChoice> Recents { get; } = new();
    public ObservableCollection<LogLineVm> LogLines { get; } = new();

    private string _selectedEngineName = string.Empty;
    public string SelectedEngineName
    {
        get => _selectedEngineName;
        set
        {
            if (!SetProperty(ref _selectedEngineName, value)) return;
            Raise(nameof(SelectedEngineIndex));
            OnEngineChanged(value);
        }
    }

    public int SelectedEngineIndex
    {
        get
        {
            for (var i = 0; i < EngineChoices.Count; i++)
                if (string.Equals(EngineChoices[i].Name, SelectedEngineName, StringComparison.OrdinalIgnoreCase))
                    return i;
            return -1;
        }
        set
        {
            if (value >= 0 && value < EngineChoices.Count)
                SelectedEngineName = EngineChoices[value].Name;
        }
    }

    private string _currentEngineDisplay = "未选择";
    public string CurrentEngineDisplay
    {
        get => _currentEngineDisplay;
        private set => SetProperty(ref _currentEngineDisplay, value);
    }

    private int _selectedModelIndex = -1;
    public int SelectedModelIndex
    {
        get => _selectedModelIndex;
        set { if (SetProperty(ref _selectedModelIndex, value)) OnModelChanged(value); }
    }

    private string _selectedModelKey = string.Empty;
    public string SelectedModelKey
    {
        get => _selectedModelKey;
        set
        {
            if (!SetProperty(ref _selectedModelKey, value) || _syncingModelKey) return;
            for (var i = 0; i < Cards.Count; i++)
            {
                if (!string.Equals(Cards[i].Key, value, StringComparison.OrdinalIgnoreCase)) continue;
                SelectedModelIndex = i;
                break;
            }
        }
    }

    private int _selectedPresetIndex;
    public int SelectedPresetIndex
    {
        get => _selectedPresetIndex;
        set
        {
            if (_presetFilling)
            {
                _selectedPresetIndex = value;
                Raise();
                return;
            }
            if (!SetProperty(ref _selectedPresetIndex, value)) return;
            if (_selModel is null) return;
            // 同源：预设切换立刻记下并重载，保证「预览 = 执行」。
            _presetPick[CurrentModelKey()] = CurrentParamPath();
            ReloadParam(); // INV 1a：选模型/切档后重读参数
        }
    }

    private string _currentPresetLabel = "默认";
    public string CurrentPresetLabel
    {
        get => _currentPresetLabel;
        private set => SetProperty(ref _currentPresetLabel, value);
    }

    private string _statusText = "准备就绪";
    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    private bool _statusIsWarning;
    public bool StatusIsWarning
    {
        get => _statusIsWarning;
        private set => SetProperty(ref _statusIsWarning, value);
    }

    private string _metricDecode = Dash;
    public string MetricDecode { get => _metricDecode; private set => SetProperty(ref _metricDecode, value); }
    private string _metricPrefill = Dash;
    public string MetricPrefill { get => _metricPrefill; private set => SetProperty(ref _metricPrefill, value); }
    private string _metricDraft = Dash;
    public string MetricDraft { get => _metricDraft; private set => SetProperty(ref _metricDraft, value); }
    private string _metricKv = Dash;
    public string MetricKv { get => _metricKv; private set => SetProperty(ref _metricKv, value); }
    private string _metricLoad = Dash;
    public string MetricLoad { get => _metricLoad; private set => SetProperty(ref _metricLoad, value); }
    private string _metricUptime = Dash;
    public string MetricUptime { get => _metricUptime; private set => SetProperty(ref _metricUptime, value); }

    private string _bottomEngine = "引擎: —";
    public string BottomEngine { get => _bottomEngine; private set => SetProperty(ref _bottomEngine, value); }
    private string _bottomModel = "模型: —";
    public string BottomModel { get => _bottomModel; private set => SetProperty(ref _bottomModel, value); }
    private string _bottomPreset = "档: —";
    public string BottomPreset { get => _bottomPreset; private set => SetProperty(ref _bottomPreset, value); }
    private string _portText = "端口: —";
    public string PortText { get => _portText; private set => SetProperty(ref _portText, value); }
    private string _vramText = "显存: —";
    public string VramText { get => _vramText; private set => SetProperty(ref _vramText, value); }

    private bool _isRunning;
    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (!SetProperty(ref _isRunning, value)) return;
            Raise(nameof(IsSessionActive));
            Raise(nameof(CanSelectConfiguration));
            RefreshCanExecute();
        }
    }

    private bool _isStarting;
    public bool IsStarting
    {
        get => _isStarting;
        private set
        {
            if (!SetProperty(ref _isStarting, value)) return;
            Raise(nameof(IsSessionActive));
            Raise(nameof(CanSelectConfiguration));
            RefreshCanExecute();
        }
    }

    private bool _isStopping;
    public bool IsStopping
    {
        get => _isStopping;
        private set
        {
            if (!SetProperty(ref _isStopping, value)) return;
            Raise(nameof(CanSelectConfiguration));
            RefreshCanExecute();
        }
    }

    public bool IsSessionActive => IsRunning || IsStarting;
    public bool CanStart => !IsRunning && !IsStarting && !_stopping &&
                            _selEngine is not null && _selModel is not null;
    public bool CanStop => (IsRunning || IsStarting) && !_stopping;
    public bool CanSelectConfiguration => !IsRunning && !IsStarting && !IsStopping && !_stopping;
    public bool CanOpenBench => IsRunning && _launch.CurrentRun?.Plan?.Endpoint is not null;
    public bool CanOpenWeb => IsRunning &&
                              _launch.CurrentRun?.Plan is { Endpoint: not null, Capabilities.WebUiEnabled: true };

    /// <summary>P0-2：启动按钮不再消失，禁用原因写进按钮 ToolTip 与命令头副行。</summary>
    public string StartHint
    {
        get
        {
            if (_stopping) return "正在停止…";
            if (IsRunning || IsStarting) return "会话已启动";
            if (_engines.Count == 0) return "引擎目录为空 · 检查 config.json";
            if (_selEngine is null) return "先选一个引擎";
            if (_selModel is null) return _models.Count == 0 ? "该引擎下没有可用模型" : "先选一个模型";
            return "用当前选择启动服务";
        }
    }

    private double _metricsOpacity = 0.55;
    /// <summary>P2-14：颜色只留给状态；无读数 / 陈旧用整格透明度表达。</summary>
    public double MetricsOpacity
    {
        get => _metricsOpacity;
        private set => SetProperty(ref _metricsOpacity, value);
    }

    private string _mainViewMode = "prepare";
    public string MainViewMode
    {
        get => _mainViewMode;
        set
        {
            if (value == _mainViewMode) return;
            if (value == "bench") EnsureBenchVm();
            var leavingMonitor = _mainViewMode == "monitor";
            SetProperty(ref _mainViewMode, value);
            // 采样由可见性驱动：监控页/独立壳进出时改引用计数，页面关掉就停表。
            if (leavingMonitor) _monitorVm?.DetachView();
            if (value == "monitor") EnsureMonitorVm().AttachView();
            Raise(nameof(IsPrepareView));
            Raise(nameof(IsRunView));
            Raise(nameof(IsBenchView));
            Raise(nameof(IsMonitorView));
        }
    }

    public bool IsPrepareView => MainViewMode == "prepare";
    public bool IsRunView => MainViewMode == "run";
    public bool IsBenchView => MainViewMode == "bench";
    public bool IsMonitorView => MainViewMode == "monitor";

    private bool _hasRunSession;
    public bool HasRunSession
    {
        get => _hasRunSession;
        private set
        {
            SetProperty(ref _hasRunSession, value);
        }
    }

    private bool _hasLogLines;
    // IR-07：可见行计数增量维护，避免每次 flush 都全表 Count 两遍。
    private int _visibleWarn;
    private int _visibleError;
    public bool HasLogLines
    {
        get => _hasLogLines;
        private set => SetProperty(ref _hasLogLines, value);
    }

    /// <summary>P1-9：日志计数徽章只在有告警时出现，有错误才转 Danger。</summary>
    /// <summary>本会话的错误是否曾因超过 2000 行窗口被裁掉（IR-04：跳错要能区分「没有」与「已滚出」）。</summary>
public bool HasTrimmedErrors => _trimmedErrors || _launch.Output.Snapshot().TrimmedErrors > 0;

public bool HasLogIssues => SessionWarningCount + SessionErrorCount > 0;
    public bool HasLogErrors => SessionErrorCount > 0;

    /// <summary>P0-3：最近为空时整块隐藏。</summary>
    public bool HasRecents => Recents.Count > 0;

    private string _sessionLogSummary = "0 警告 · 0 错误";
    public string SessionLogSummary
    {
        get => _sessionLogSummary;
        private set => SetProperty(ref _sessionLogSummary, value);
    }

    private int _sessionWarningCount;
    public int SessionWarningCount
    {
        get => _sessionWarningCount;
        private set
        {
            SetProperty(ref _sessionWarningCount, value);
            Raise(nameof(HasLogIssues));
        }
    }

    private int _sessionErrorCount;
    public int SessionErrorCount
    {
        get => _sessionErrorCount;
        private set
        {
            SetProperty(ref _sessionErrorCount, value);
            Raise(nameof(HasLogIssues));
            Raise(nameof(HasLogErrors));
        }
    }

    private string _runStatusLabel = "未运行";
    public string RunStatusLabel
    {
        get => _runStatusLabel;
        private set => SetProperty(ref _runStatusLabel, value);
    }

    private string _commandMeta = "选择引擎与模型";
    public string CommandMeta
    {
        get => _commandMeta;
        private set => SetProperty(ref _commandMeta, value);
    }

    private string _activeEndpointValue = "—";
    public string ActiveEndpointValue
    {
        get => _activeEndpointValue;
        private set => SetProperty(ref _activeEndpointValue, value);
    }

    private string _activePresetValue = "—";
    public string ActivePresetValue
    {
        get => _activePresetValue;
        private set => SetProperty(ref _activePresetValue, value);
    }

    private string _vramToolTip = "还没有读到显存余量。";
    /// <summary>P1-6：显存结论只在不足时挂横幅，细节走摘要行与这个 ToolTip。</summary>
    public string VramToolTip
    {
        get => _vramToolTip;
        private set => SetProperty(ref _vramToolTip, value);
    }

    private string _sessionRunIdText = string.Empty;
    public string SessionRunIdText
    {
        get => _sessionRunIdText;
        private set => SetProperty(ref _sessionRunIdText, value);
    }

    private bool _autoScroll = true;
    public bool AutoScroll
    {
        get => _autoScroll;
        set
        {
            if (SetProperty(ref _autoScroll, value))
                Raise(nameof(AutoScrollActionText));
        }
    }

    public string AutoScrollActionText => AutoScroll ? "暂停跟随" : "跟随日志末尾";

    private int _logFilter;
    public int LogFilter
    {
        get => _logFilter;
        set { if (SetProperty(ref _logFilter, value)) RebuildLogFromHistory(); }
    }

    public ICommand RefreshCommand { get; }
    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand CopyCommand { get; }
    public ICommand ClearLogCommand { get; }
    public ICommand ToggleAutoScrollCommand { get; }
    public ICommand OpenEnvironmentCommand { get; }
    public ICommand OpenParamFileCommand { get; }
    public ICommand OpenConfigFileCommand { get; }
    public ICommand OpenWebCommand { get; }
    public ICommand OpenLogsCommand { get; }
    /// <summary>模型空态里的出口：直接打开模型目录（路径来自 catalog / config）。</summary>
    public ICommand OpenModelDirCommand { get; }
    public ICommand OpenEngineDirCommand { get; }
    public ICommand EditDirectoriesCommand { get; }

    /// <summary>rail「设置」→「电费设置…」：每千瓦时单价与币种，存 ui-state.json。</summary>
    public ICommand EditElectricityCommand { get; }
    public ICommand ExportLogCommand { get; }
    public ICommand ShowConfigWarningsCommand { get; }
    public ICommand NextErrorCommand { get; }
        public ICommand OpenMonitorWindowCommand { get; }
    /// <summary>左侧栏页签：参数为 prepare / run / bench / monitor。</summary>
    public ICommand SwitchModeCommand { get; }
    /// <summary>左侧栏收起 / 展开（收起后只剩图标；仅本次运行有效，不写 ui-state）。</summary>
    public ICommand ToggleRailCommand { get; }

    private bool _isRailExpanded = true;
    public bool IsRailExpanded
    {
        get => _isRailExpanded;
        set => SetProperty(ref _isRailExpanded, value);
    }

    /// <summary>测速页 / 监控页的 VM；页面容器与独立监控壳都绑这两个属性。</summary>
    public BenchViewModel? BenchVm
    {
        get => _benchVm;
        private set => SetProperty(ref _benchVm, value);
    }

    public MonitorViewModel? MonitorVm
    {
        get => _monitorVm;
        private set => SetProperty(ref _monitorVm, value);
    }
    public IDialogService Dialogs => _dialogs;

    /// <summary>日志追加信号：MainView 收到后把 ListBox 滚到最后一行。</summary>
    public event Action? ScrollRequested;

    public event Action? NextErrorRequested;

    /// <summary>通知播报（App 层统一交给 INotificationService）——只在状态确实变化时发。</summary>
    public readonly record struct Announcement(string Title, string Message, NotificationType Type);
    public event Action<Announcement>? Announced;

    /// <summary>托盘状态请求（App 层交给 ITrayIconService，不反写 VM 业务状态）。</summary>
    public event Action<TrayState, string?>? TrayStateChanged;

    public string ConfigWarningsText => _warnText;
    public int WarningCount => _warnCount;
    public string ConfigWarningsToolTip => _warnCount == 0 ? "没有配置警告" : _warnText;
    public string AppRoot => _cfg.AppRoot;

    private string _selectedModelTitle = "未选择模型";
    public string SelectedModelTitle
    {
        get => _selectedModelTitle;
        private set => SetProperty(ref _selectedModelTitle, value);
    }

    private string _selectedModelSubtitle = "选择引擎后再选择模型";
    public string SelectedModelSubtitle
    {
        get => _selectedModelSubtitle;
        private set => SetProperty(ref _selectedModelSubtitle, value);
    }

    private string _selectedModelMeta = "—";
    public string SelectedModelMeta
    {
        get => _selectedModelMeta;
        private set => SetProperty(ref _selectedModelMeta, value);
    }

    private string _selectedModelContext = "上下文未声明";
    public string SelectedModelContext
    {
        get => _selectedModelContext;
        private set => SetProperty(ref _selectedModelContext, value);
    }

    private string _activeContextValue = "—";
    public string ActiveContextValue
    {
        get => _activeContextValue;
        private set => SetProperty(ref _activeContextValue, value);
    }

    private string _selectedModelFile = "—";
    public string SelectedModelFile
    {
        get => _selectedModelFile;
        private set => SetProperty(ref _selectedModelFile, value);
    }

    private bool _hasSelectedModel;
    public bool HasSelectedModel
    {
        get => _hasSelectedModel;
        private set => SetProperty(ref _hasSelectedModel, value);
    }

    private bool _hasModels;
    public bool HasModels
    {
        get => _hasModels;
        private set => SetProperty(ref _hasModels, value);
    }

    private string _modelCountText = "0 个匹配项";
    public string ModelCountText
    {
        get => _modelCountText;
        private set => SetProperty(ref _modelCountText, value);
    }

    private string _endpointValue = "—";
    public string EndpointValue
    {
        get => _endpointValue;
        private set => SetProperty(ref _endpointValue, value);
    }

    private string _paramSourceText = "—";
    public string ParamSourceText
    {
        get => _paramSourceText;
        private set => SetProperty(ref _paramSourceText, value);
    }

    private string _environmentCountText = "0 条";
    public string EnvironmentCountText
    {
        get => _environmentCountText;
        private set => SetProperty(ref _environmentCountText, value);
    }

    private bool _showVramAlert;
    public bool ShowVramAlert
    {
        get => _showVramAlert;
        private set => SetProperty(ref _showVramAlert, value);
    }

    private AlertTone _vramAlertTone = AlertTone.Success;
    public AlertTone VramAlertTone
    {
        get => _vramAlertTone;
        private set => SetProperty(ref _vramAlertTone, value);
    }

    private string _vramAlertTitle = "显存预算充足";
    public string VramAlertTitle
    {
        get => _vramAlertTitle;
        private set => SetProperty(ref _vramAlertTitle, value);
    }

    private string _vramAlertDescription = string.Empty;
    public string VramAlertDescription
    {
        get => _vramAlertDescription;
        private set => SetProperty(ref _vramAlertDescription, value);
    }

    private string _launchCommandText = string.Empty;
    public string LaunchCommandText
    {
        get => _launchCommandText;
        private set => SetProperty(ref _launchCommandText, value);
    }

    private string _logPathText = "日志尚未创建";
    public string LogPathText
    {
        get => _logPathText;
        private set => SetProperty(ref _logPathText, value);
    }

    private void Announce(string title, string message, NotificationType type = NotificationType.Information)
        => Announced?.Invoke(new Announcement(title, message, type));

    private void RequestTray(TrayState state) => TrayStateChanged?.Invoke(state, _runSnapshot?.Model);

    // ---------- 线程桥 ----------

    /// <summary>Core 事件回 UI 线程：窗口关闭 guard + 吞掉 Dispatcher/控件销毁异常。</summary>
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

    internal void SetStatus(string text, bool warn = false)
    {
        var prefix = _warnCount > 0 ? $"⚠ {_warnCount} 项配置警告 · " : string.Empty;
        StatusText = prefix + text;
        StatusIsWarning = warn || _warnCount > 0;
    }

    private void RefreshCanExecute()
    {
        Raise(nameof(CanStart));
        Raise(nameof(CanStop));
        Raise(nameof(CanSelectConfiguration));
        Raise(nameof(CanOpenBench));
        Raise(nameof(CanOpenWeb));
        Raise(nameof(StartHint));
    }

    internal void MarkClosing() => _closing = true;

    internal void SetWindowVisible(bool visible)
    {
        if (_disposed || _closing) return;
        if (!visible)
        {
            _logTimer.Stop();
            _metricsTimer.Stop();
            return;
        }

        if (!_logTimer.IsEnabled) _logTimer.Start();
        if (!_metricsTimer.IsEnabled) _metricsTimer.Start();
        Interlocked.Exchange(ref _logPending, 1);
        UpdateRunState();
        UpdateMetrics();
    }

    // ---------- 扫描 / 选择 ----------

    private void RefreshAll() => _ = RefreshAllAsync();

    // IR-06：async void 会把异常抛进同步上下文；返回 Task 后失败有落点（catch 在方法内），
    // 且 try 覆盖全部可能抛的语句（取消旧 CTS 走 CancelRefresh，新建 CTS 失败也只是扫描失败）。
    private async Task RefreshAllAsync()
    {
        if (_closing) return;

        var gen = ++_scanGeneration;
        CancellationTokenSource? cts = null;
        try
        {
            CancelRefresh();
            cts = new CancellationTokenSource();
            _refreshCts = cts;
            var token = cts.Token;

            var result = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var snapshot = _cfg.LoadSnapshot();
                var catalog = _catalogService.Scan(snapshot.Config, gen, snapshot.Diagnostics, token);
                return (snapshot, catalog);
            }, token).ConfigureAwait(true);

            if (_closing || gen != _scanGeneration) return;
            var apply = _cfg.ApplySnapshot(result.snapshot);
            if (!apply.Applied)
            {
                SetStatus(apply.Diagnostic?.Message ?? "配置不可用", true);
                return;
            }
            ApplyCatalog(result.catalog);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!_closing && gen == _scanGeneration) SetStatus("扫描失败: " + ex.Message, true);
        }
        finally
        {
            cts?.Dispose();
            if (ReferenceEquals(_refreshCts, cts)) _refreshCts = null;
        }
    }

    /// <summary>取消上一轮扫描；CTS 可能已被释放、取消回调也可能抛 —— 取消失败不该阻断本轮扫描。</summary>
    private void CancelRefresh()
    {
        try { _refreshCts?.Cancel(); } catch (Exception) { }
    }

    private void ApplyCatalog(CatalogSnapshot snapshot)
    {
        _catalog = snapshot;
        _engines = snapshot.Engines.ToList();

        EngineChoices.Clear();
        foreach (var e in _engines)
        {
            var detail = string.IsNullOrEmpty(e.BinaryPath)
                ? e.ModelFormat
                : $"{e.ModelFormat} · {Path.GetFileName(e.BinaryPath)}";
            EngineChoices.Add(new EngineChoice(e.Name, e.Display, e.ModelFormat, detail));
        }

        var prevEngine = _selEngine?.Name ?? _ui.Engine;
        var prevModel = _selModel is not null
            ? ConfigService.ModelKey(CatalogModelDir, _selModel.Path)
            : _ui.Model;

        // 引擎名没变时 SelectedEngineName 的 setter 不会重跑 OnEngineChanged，而目录一换模型集合就变了；
        // 显式重建一次，否则「目录设置 / 重新扫描」后模型列表还是旧的。
        if (_selEngine is not null) OnEngineChanged(_selEngine.Name);

        // 先恢复选择（级联 OnEngineChanged/OnModelChanged），再写状态。
        if (!RestoreSelection(prevEngine, prevModel) && _engines.Count > 0)
        {
            SelectedEngineName = _engines[0].Name;
        }
        if (_models.Count > 0 && SelectedModelIndex < 0) SelectedModelIndex = 0;

        // 引擎级诊断（缺 exe、格式不认识）已经在引擎选择里体现，配置警告只算其余项；
        // 弹窗要逐条列出全部，所以原文留着，不在这里拼成一句。
        _warnLines = snapshot.Diagnostics
            .Where(d => d.Kind != CatalogDiagnosticKind.Engine)
            .Select(d => d.Message)
            .ToArray();
        _warnCount = _warnLines.Length;
        _warnText = string.Join("\n", _warnLines);
        Raise(nameof(ConfigWarningsText));
        Raise(nameof(WarningCount));
        Raise(nameof(ConfigWarningsToolTip));
        SetStatus(_engines.Count == 0
            ? $"未加载到引擎 · 配置根 {_cfg.AppRoot}"
            : _warnCount > 0 ? $"配置已加载（{_warnCount} 项警告）" : "配置已加载",
            _engines.Count == 0);
        // 配置加载完就刷新「最近」：引擎显示名来自本次快照，启动时再补一次。
        RefreshRecents();
        UpdateRunState();
    }

    private bool RestoreSelection(string? engineName, string? modelKey)
    {
        var engine = _engines.FirstOrDefault(e => string.Equals(e.Name, engineName, StringComparison.OrdinalIgnoreCase));
        if (engine is null) return false;
        SelectedEngineName = engine.Name;

        if (string.IsNullOrEmpty(modelKey)) return true;
        for (var i = 0; i < _models.Count; i++)
        {
            if (string.Equals(ConfigService.ModelKey(CatalogModelDir, _models[i].Path), modelKey,
                    StringComparison.OrdinalIgnoreCase))
            {
                SelectedModelIndex = i;
                return true;
            }
        }
        return false;
    }

    private void OnEngineChanged(string name)
    {
        _selEngine = _engines.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
        CurrentEngineDisplay = _selEngine?.Display ?? "未选择";
        _selModel = null;
        _syncingModelKey = true;
        SelectedModelKey = string.Empty;
        _syncingModelKey = false;
        _selParam = null;
        _models = new List<Model>();
        Cards.Clear();
        HasModels = false;
        ModelCountText = "0 个匹配项";
        Presets.Clear();
        SelectedModelIndex = -1;

        if (_selEngine is not null)
        {
            _models = _catalog?.ModelsFor(_selEngine.Name).ToList() ?? new List<Model>();
            for (var i = 0; i < _models.Count; i++) Cards.Add(BuildCard(_models[i]));
            HasModels = _models.Count > 0;
            ModelCountText = $"{_models.Count} 个匹配项";
        }

        FillPresets();
        ReloadParam(); // INV 1a：换引擎后参数卡清空/重读
        UpdateMetrics();
        UpdateRunState();
        SetStatus(_models.Count == 0 ? "该引擎下没有可用模型" : $"引擎: {CurrentEngineDisplay}");

        _ui.Engine = _selEngine?.Name ?? string.Empty;
        if (_selEngine is not null) _ui.Save(_cfg.AppRoot);
    }

    private void OnModelChanged(int index)
    {
        _selModel = index >= 0 && index < _models.Count ? _models[index] : null;
        _syncingModelKey = true;
        SelectedModelKey = _selModel is null ? string.Empty : ConfigService.ModelKey(CatalogModelDir, _selModel.Path);
        _syncingModelKey = false;
        FillPresets();
        ReloadParam(); // INV 1a：选模型即重读参数，保证「预览 = 执行」
        UpdateRunState();

        if (_selModel is not null && _selEngine is not null)
        {
            _ui.Engine = _selEngine.Name;
            _ui.Model = ConfigService.ModelKey(CatalogModelDir, _selModel.Path);
            _ui.Save(_cfg.AppRoot);
        }
    }

    private void FillPresets()
    {
        _presetFilling = true;
        Presets.Clear();
        _presetPaths.Clear();
        Presets.Add(new PresetChoice("默认", string.Empty));
        if (_selModel is not null)
        {
            foreach (var tier in _selModel.Presets.OrderBy(t => t.Tag, StringComparer.OrdinalIgnoreCase))
            {
                _presetPaths[tier.Tag] = tier.Path;
                Presets.Add(new PresetChoice(tier.Tag, tier.Tag));
            }
        }

        var want = _selModel is not null && _presetPick.TryGetValue(CurrentModelKey(), out var saved)
            ? saved
            : string.Empty;
        var index = 0;
        if (!string.IsNullOrEmpty(want))
        {
            for (var i = 1; i < Presets.Count; i++)
            {
                if (_presetPaths.TryGetValue(Presets[i].Tag, out var path) &&
                    string.Equals(path, want, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    break;
                }
            }
        }
        SelectedPresetIndex = index;
        _presetFilling = false;
        CurrentPresetLabel = index >= 0 && index < Presets.Count ? Presets[index].Label : "默认";
    }

    private string CatalogEngineDir => _catalog?.EngineDir ?? _cfg.Current.EngineDir;
    private string CatalogModelDir => _catalog?.ModelDir ?? _cfg.Current.ModelDir;
    private string CatalogTemplateDir => _catalog?.TemplateDir ?? _cfg.Current.TemplateDir;

    private string CurrentModelKey()
        => _selModel is null ? string.Empty : ConfigService.ModelKey(CatalogModelDir, _selModel.Path);

    private string CurrentParamPath()
    {
        if (_selModel is null) return string.Empty;
        var tag = SelectedPresetIndex > 0 && SelectedPresetIndex < Presets.Count
            ? Presets[SelectedPresetIndex].Tag
            : string.Empty;
        if (!string.IsNullOrEmpty(tag) &&
            _presetPaths.TryGetValue(tag, out var path) &&
            File.Exists(path)) return path;
        return _selModel.ParamPath;
    }

    private string CurrentParamTier()
    {
        if (_selEngine is null) return string.Empty;
        if (_selEngine.ModelIsConfigFile) return "配置内参数";
        var tag = SelectedPresetIndex > 0 && SelectedPresetIndex < Presets.Count
            ? Presets[SelectedPresetIndex].Tag
            : string.Empty;
        if (!string.IsNullOrEmpty(tag)) return tag;
        return _selModel?.HasParamFile == true ? "默认" : "引擎默认";
    }

    private LaunchPlan? BuildCurrentPlan(int? portOverride = null)
    {
        if (_selEngine is null || _selModel is null) return null;
        return LaunchPlanBuilder.Build(_selEngine, _selModel, _selParam, _selectedEnv, portOverride, CurrentParamTier());
    }

    // INV 1：预览与执行同源。选模型/切档（上面两处）与启动前（StartAsync）各调一次。
    private void ReloadParam()
    {
        if (_selEngine is not null && _selModel is not null)
        {
            var result = _ps.Read(CurrentParamPath(), CatalogModelDir, CatalogTemplateDir, _selEngine,
                _catalog?.ModelFormats.ToList() ?? new List<string>());
            _selParam = result.Param;
        }
        else
        {
            _selParam = null;
        }
        UpdateParamCard();
    }

    private void UpdateParamCard()
    {
        var plan = BuildCurrentPlan();
        LaunchCommandText = plan?.LogCommand ?? string.Empty;
        if (_selModel is not null)
        {
            var envRead = _cfg.ReadModelEnv(_selModel.Path);
            _selectedEnv = envRead.Environment;
        }
        else
        {
            _selectedEnv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        UpdateSelectionSummary(plan);
    }

    private void UpdateSelectionSummary(LaunchPlan? plan)
    {
        HasSelectedModel = _selModel is not null;
        SelectedModelTitle = _selModel is null
            ? "未选择模型"
            : Path.GetFileNameWithoutExtension(_selModel.Path);
        SelectedModelFile = _selModel?.Path ?? "—";
        SelectedModelMeta = _selModel is null
            ? "—"
            : $".{_selEngine?.ModelFormat ?? "model"} · " +
              $"{(_selModel.SizeBytes < 0 ? Dash : FormatSize(_selModel.SizeBytes))} · {CurrentParamTier()}";
        var selectedCard = Cards.FirstOrDefault(c => c.Key == SelectedModelKey);
        SelectedModelSubtitle = _selModel is null
            ? "选择引擎后再选择模型"
            : string.IsNullOrEmpty(selectedCard?.Sub)
                ? "模型位于配置的模型目录根"
                : selectedCard.Sub;
        SelectedModelContext = CurrentContextText();
        EndpointValue = plan?.Endpoint is { } ep ? ep.Display : "—";
        ParamSourceText = _selEngine?.ModelIsConfigFile == true
            ? "模型配置"
            : _selParam?.HasFile == true ? Path.GetFileName(_selParam.SourceFile) : "引擎默认参数";
        EnvironmentCountText = $"{_selectedEnv.Count} 条";
    }

    private string CurrentContextText()
        => ContextTextFromArgs(_selParam?.Args);

    private static string ContextTextFromArgs(IReadOnlyList<string>? args)
    {
        if (args is null) return "上下文未声明";
        for (var i = 0; i < args.Count - 1; i++)
        {
            if (args[i] is not ("--max-context" or "--ctx-size" or "--ctx" or "-c")) continue;
            if (long.TryParse(args[i + 1], out var tokens) && tokens > 0)
                return tokens >= 1024
                    ? $"{tokens / 1024d:0.#}K 上下文"
                    : $"{tokens} 上下文";
            return args[i + 1];
        }
        return "上下文未声明";
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024L * 1024) return $"{bytes / 1024d:0} KB";
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (1024d * 1024 * 1024):0.00} GB";
        return $"{bytes / (1024d * 1024):0} MB";
    }

    private ModelCard BuildCard(Model m)
    {
        var bytes = m.SizeBytes;
        var totalTiers = (m.HasParamFile ? 1 : 0) + m.Presets.Count;
        var tier = _selEngine?.ModelIsConfigFile == true
            ? "配置内"
            : totalTiers <= 1 ? "默认档" : $"{totalTiers} 档";
        var dir = CatalogModelDir;
        var rel = m.Path.StartsWith(dir, StringComparison.OrdinalIgnoreCase)
            ? m.Path[dir.Length..].TrimStart('\\', '/')
            : string.Empty;
        var slash = rel.LastIndexOfAny(new[] { '\\', '/' });
        var sub = slash > 0 ? rel[..slash] : string.Empty;
        var format = "." + (_selEngine?.ModelFormat ?? string.Empty);
        var size = bytes < 0 ? Dash : FormatSize(bytes);
        var title = Path.GetFileNameWithoutExtension(m.Path);
        // 量化档从文件名里抓（Q4_K_M / Q8_0 / F16 …），抓不到就不显示，不编造。
        var quant = string.Empty;
        foreach (var part in title.Split(new[] { '-', '_', '.' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Length >= 2 && (part[0] == 'Q' || part[0] == 'q') && char.IsDigit(part[1]))
            {
                quant = part.ToUpperInvariant();
                break;
            }
            if (part.Equals("F16", StringComparison.OrdinalIgnoreCase) ||
                part.Equals("F32", StringComparison.OrdinalIgnoreCase))
            {
                quant = part.ToUpperInvariant();
                break;
            }
        }
        return new ModelCard(ConfigService.ModelKey(CatalogModelDir, m.Path),
            title, sub, format, size, tier, quant,
            $"{title}\n{sub}\n{format} · {size} · {tier}");
    }

    // ---------- 启动 / 停止 ----------

    private async Task StartAsync()
    {
        if (_launch.IsRunning || _stopping || _selEngine is null || _selModel is null) return;
        if (Owner is not Visual owner) return;

        ReloadParam(); // INV 1b：启动前第二次重读（参数文件在外部改过也要生效）
        var plan = BuildCurrentPlan();
        if (plan is null) return;

        if (plan.Endpoint is { } endpoint && !LaunchProbe.IsPortFree(endpoint.BindHost, endpoint.Port))
        {
            var alt = LaunchProbe.FindFreePort(endpoint.BindHost, endpoint.Port);
            var occupier = LaunchProbe.OccupierOf(endpoint.Port);
            var who = string.IsNullOrEmpty(occupier) ? "未知进程" : occupier;
            var msg = $"端口 {endpoint.Display} 已被 {who} 占用。" +
                      (alt is null ? string.Empty : $"\n建议使用替代端口 {alt}。");
            _ = owner;
            var useAlt = await _dialogs.ConfirmAsync("端口被占用", msg, "使用替代端口", "仍用原端口");
            if (useAlt && alt is int port) plan = BuildCurrentPlan(port) ?? plan;
        }

        HasRunSession = true;
        MainViewMode = "run";
        ClearLog();
        try { _logFile.Begin(_cfg.AppRoot, _selEngine.Display); }
        catch (ObjectDisposedException) { }
        if (!string.IsNullOrEmpty(_logFile.Path))
            LogPathText = "日志写入 " + Path.GetRelativePath(_cfg.AppRoot, _logFile.Path);

        long runId;
        string error;
        try { runId = _launch.Start(plan, out error); }
        catch (Exception ex)
        {
            SetStatus("启动异常: " + ex.Message, true);
            RequestTray(TrayState.Error);
            await _dialogs.ShowAsync("启动失败", ex.Message, "启动引擎时发生异常。",
                new[] { new DialogAction("确定", "ok", ButtonVariant.Primary) });
            return;
        }

        if (runId > 0)
        {
            // INV 3：测速口径在启动那一刻定格 —— 之后改选模型不影响本次运行的摘要/提示。
            _runSnapshot = new RunSnapshot(
                _selEngine.Display,
                _selModel.Display,
                CurrentParamTier(),
                ContextTextFromArgs(plan.Arguments),
                runId);
            RememberRecent();
            UpdateRunState();
            SetStatus("运行中");
            RequestTray(TrayState.Running);
            Announce("已启动", $"「{_selModel.Display}」正在加载…");
            StartProbe(runId);
        }
        else
        {
            SetStatus("启动失败: " + error, true);
            RequestTray(TrayState.Error);
            await _dialogs.ShowAsync("启动失败", error, "请检查引擎路径与参数。",
                new[] { new DialogAction("确定", "ok", ButtonVariant.Danger) });
        }
    }

    private async Task StopAsync()
    {
        if (_stopping) return;
        if (!_launch.IsRunning)
        {
            // 引擎可能已自行退出；此时事件回调会更新状态，但补一次兜底避免状态栏停在「运行中」。
            if (_launch.CurrentRunId != 0)
            {
                SetStatus("已停止");
                UpdateRunState();
            }
            return;
        }
        // 测速还在跑时先确认：停引擎会连带让测速失效，确认后先取消测速。
        if (!await ConfirmBenchCloseAsync()) return;
        _benchVm?.StopCommand.Execute(null);
        _stopping = true;
        RefreshCanExecute();
        try
        {
            var result = await _launch.StopAsync();
            if (!result.Success)
            {
                SetStatus("停止失败: " + (result.Error ?? "进程仍在运行"), true);
                RequestTray(TrayState.Warning);
            }
            else
            {
                SetStatus("已停止");
                RequestTray(TrayState.Idle);
                Announce("已停止", "引擎已停止，显存已释放");
            }
        }
        finally
        {
            _stopping = false;
            UpdateRunState();
            RefreshCanExecute();
        }
    }

    private void StartProbe(long runId)
    {
        StopProbe();
        _probeCts = new CancellationTokenSource();
        _ = ProbeReadyAsync(runId, _probeCts.Token);
    }

    /// <summary>IR-02：与测速窗同一套 HTTP 就绪口径（HTTP GET /v1/models）；引擎停了就取消，探测任务 1 秒内归零。</summary>
    private async Task ProbeReadyAsync(long runId, CancellationToken cancel)
    {
        var plan = _launch.CurrentRun?.Plan;
        if (plan?.Endpoint is not { } endpoint) return;

        BenchProbeResult result;
        try
        {
            result = await ReadyProbe.WaitAsync(endpoint, plan.ApiKey, TimeSpan.FromSeconds(30), cancel)
                                     .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            result = new BenchProbeResult { Reason = "就绪探测失败：" + ex.Message };
        }
        if (cancel.IsCancellationRequested) return;

        UiPost(() =>
        {
            if (_launch.CurrentRunId != runId) return;
            if (result.Ready)
            {
                SetStatus("服务已就绪 · " + endpoint.Display);
                RequestTray(TrayState.Running);
                Announce("服务已就绪", endpoint.Display + " 的 /v1/models 已应答");
            }
            else
            {
                SetStatus(result.Reason, true);
                RequestTray(TrayState.Warning);
            }
        });
    }

    private void StopProbe()
    {
        try { _probeCts?.Cancel(); } catch (Exception) { }
        _probeCts?.Dispose();
        _probeCts = null;
    }

    private static string VramBudgetNote((double FreeMib, double NeedMib)? budget)
    {
        if (budget is not { } value) return string.Empty;
        var (freeMib, needMib) = value;
        // P1-6：充足时结论就在这一行（✓），不足保留 ⚠ 前缀；细节进 VramToolTip。
        return freeMib >= needMib
            ? $"{freeMib / 1024:0.0} / {needMib / 1024:0.00} GB 可用 ✓"
            : $"⚠ {freeMib / 1024:0.0} / {needMib / 1024:0.00} GB 可用";
    }

    private (double FreeMib, double NeedMib)? VramBudget()
    {
        var probe = SystemSampler.ProbeVram();
        if (probe is null || _selModel is null || _selModel.SizeBytes < 0) return null;
        return (probe.Value.FreeMib, _selModel.SizeBytes / (1024d * 1024));
    }

    private void CopyCommandLine()
    {
        if (_selEngine is null || _selModel is null) return;
        ReloadParam(); // 与启动同源
        var plan = BuildCurrentPlan();
        if (plan is null) return;
        try
        {
            var top = Owner is null ? null : TopLevel.GetTopLevel(Owner);
            _ = top?.Clipboard?.SetTextAsync(plan.DisplayCommand);
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    // ---------- 状态 / 指标 ----------

    private void UpdateRunState()
    {
        var active = _launch.CurrentRun;
        var state = _stopping ? RunState.Stopping : active?.State ?? RunState.Idle;
        IsRunning = _launch.IsRunning;
        IsStarting = state == RunState.Starting;
        IsStopping = state == RunState.Stopping;
        if (active is { RunId: > 0 }) HasRunSession = true;

        RunStatusLabel = state switch
        {
            RunState.Starting => "正在启动",
            RunState.Running when !string.IsNullOrEmpty(active?.Error) => "停止失败",
            RunState.Running => "运行中",
            RunState.Stopping => "正在停止",
            RunState.Stopped => "已停止",
            RunState.Failed => "运行失败",
            _ => HasRunSession ? "已停止" : "未运行",
        };

        var plan = active?.Plan ?? BuildCurrentPlan();
        // P1-5：模型名只留标题栏；命令头讲当前态 —— 状态在药丸，这里只给时长 / 不能启动的原因。
        CommandMeta = IsRunning || IsStarting
            ? "已运行 " + FormatUptime(_launch.Uptime)
            : StartHint;

        // 运行中显示启动那刻的快照；未运行显示当前选择（INV 3）。
        BottomEngine = "引擎: " + (_runSnapshot is not null && IsRunning ? _runSnapshot.Engine : CurrentEngineDisplay);
        BottomModel = "模型: " + (_runSnapshot is not null && IsRunning
            ? _runSnapshot.Model
            : (_selModel is null ? Dash : Path.GetFileNameWithoutExtension(_selModel.Path)));
        BottomPreset = "档: " + (_runSnapshot is not null && IsRunning
            ? _runSnapshot.Preset
            : CurrentParamTier());

        PortText = plan?.Endpoint is { } ep
            ? $"端口: {ep.Display}"
            : "端口: —";
        EndpointValue = plan?.Endpoint is { } endpoint ? endpoint.Display : "—";

        var vramBudget = VramBudget();
        var vram = VramBudgetNote(vramBudget);
        VramText = string.IsNullOrEmpty(vram) ? "—" : vram;
        UpdateVramSummary(vramBudget);

        ActiveEndpointValue = EndpointValue;
        ActivePresetValue = active?.Plan?.ParameterTier ?? _runSnapshot?.Preset ?? CurrentParamTier();
        ActiveContextValue = active?.Plan is { } activePlan
            ? ContextTextFromArgs(activePlan.Arguments)
            : _runSnapshot?.Context ?? "—";
        SessionRunIdText = active is { RunId: > 0 } ? $"#{active.RunId}" : string.Empty;
        if (!string.IsNullOrEmpty(_logFile.Path))
            LogPathText = "日志写入 " + Path.GetRelativePath(_cfg.AppRoot, _logFile.Path);
        RefreshCanExecute();
    }

    private void UpdateVramSummary((double FreeMib, double NeedMib)? budget)
    {
        if (budget is not { } value)
        {
            VramToolTip = "还没有读到显存余量：本机没报 GPU 预算，或模型大小未知。";
            ShowVramAlert = false;
            return;
        }

        var (freeMib, needMib) = value;
        var freeGb = freeMib / 1024;
        var needGb = needMib / 1024;
        // P1-6：告警的信息量来自稀缺 —— 只有不足 / 未知才挂横幅，充足时结论留在摘要行。
        ShowVramAlert = freeMib < needMib;
        if (!ShowVramAlert)
        {
            VramToolTip = $"模型权重约 {needGb:0.00} GB，当前余量 {freeGb:0.0} GB 可覆盖。";
            return;
        }

        VramAlertTone = AlertTone.Warning;
        VramAlertTitle = "显存可能不足";
        VramAlertDescription = $"模型权重约 {needGb:0.00} GB，可用显存少 {needGb - freeGb:0.0} GB。";
        VramToolTip = VramAlertDescription;
    }

    private static string FormatUptime(TimeSpan? uptime)
        => uptime is { } u ? $"{(int)u.TotalHours:00}:{u.Minutes:00}:{u.Seconds:00}" : "—";

    private void UpdateMetrics()
    {
        var output = _launch.Output.Snapshot();
        var live = output.RunId == _launch.CurrentRunId ? output.Live : EngineLiveSnapshot.Empty;
        var running = _launch.IsRunning;
        var now = DateTime.Now;

        var tpsOk = running && live.TokSFreshness == LiveGenParser.Freshness.Live &&
                    now - live.TokSAt <= MetricStaleAfter;
        var pfOk = running && live.PrefillFreshness != LiveGenParser.Freshness.None &&
                   now - live.PrefillAt <= MetricStaleAfter;
        var draftOk = running && live.DraftFreshness != LiveGenParser.Freshness.None &&
                      now - live.PrefillAt <= MetricStaleAfter;

        // INV 5：6 秒无新读数一律写「—」，绝不用 0 顶替。
        SetMetric(nameof(MetricDecode), tpsOk && live.TokSPerSec is double tps ? $"{tps:0.0} tok/s" : Dash);
        SetMetric(nameof(MetricPrefill), pfOk && live.PrefillTokSPerSec is double pf ? $"{pf:0.0} tok/s" : Dash);
        SetMetric(nameof(MetricDraft), draftOk && live.DraftPct is double dp ? $"{dp:0} %" : Dash);
        SetMetric(nameof(MetricKv),
            running && output.KvCapacity is > 0 && live.PromptTotal is > 0
                ? $"{live.PromptTotal}/{output.KvCapacity}"
                : Dash);
        SetMetric(nameof(MetricLoad), running && live.LoadPercent is > 0 ? $"{live.LoadPercent:0} %" : Dash);
        var uptime = running ? _launch.Uptime : null;
        SetMetric(nameof(MetricUptime),
            uptime is { } u ? $"{(int)u.TotalMinutes:00}:{u.Seconds:00}" : Dash);
        MetricsOpacity = tpsOk || pfOk || draftOk ? 1.0 : 0.55;
        if (running) CommandMeta = "已运行 " + FormatUptime(uptime);
    }

    private void SetMetric(string name, string value)
    {
        switch (name)
        {
            case nameof(MetricDecode): if (MetricDecode != value) MetricDecode = value; break;
            case nameof(MetricPrefill): if (MetricPrefill != value) MetricPrefill = value; break;
            case nameof(MetricDraft): if (MetricDraft != value) MetricDraft = value; break;
            case nameof(MetricKv): if (MetricKv != value) MetricKv = value; break;
            case nameof(MetricLoad): if (MetricLoad != value) MetricLoad = value; break;
            case nameof(MetricUptime): if (MetricUptime != value) MetricUptime = value; break;
        }
    }

    // ---------- 日志 ----------

    private void OnOutputLineAdded(EngineLogEntry entry)
    {
        lock (_logFileGate)
        {
            if (_logFileRunId == entry.RunId) _logFile.Write(entry.Text);
        }
        if (_closing || _disposed) return;
        Interlocked.Exchange(ref _logPending, 1);
    }

    private void OnOutputSessionChanged(long runId)
    {
        lock (_logFileGate) _logFileRunId = runId;
        UiPost(() =>
        {
            if (_launch.CurrentRunId != runId) return;
            ResetLogView();
        });
    }

    private void OnEngineExited(long runId, int code, bool userRequested)
        => UiPost(() =>
        {
            if (_launch.CurrentRunId != runId) return; // INV 2
            var failed = !userRequested && code != 0;  // 主动 taskkill 也会得到 code 1
            SetStatus(failed ? $"引擎异常退出 (code {code})" : "已停止", failed);
            UpdateRunState();
            if (failed)
            {
                RequestTray(TrayState.Error);
                Announce("引擎异常退出", $"退出代码 {code}，详见日志目录", NotificationType.Error);
            }
            else
            {
                RequestTray(TrayState.Idle);
                Announce("引擎已退出", $"退出代码 {code}");
            }
        });

    private void OnRunChanged(ActiveRun run)
        => UiPost(() =>
        {
            if (_launch.CurrentRunId != run.RunId) return;
            // 换会话后旧测速页的数据已不属于当前引擎：整个 VM 作废，下次进测速页重建。
            if (_benchVm is not null && _benchVm.RunId != run.RunId)
            {
                try { _benchVm.Dispose(); } catch { }
                BenchVm = null;
                // 测速页正开着时立刻换成新会话（或会话结束后换回预览）的 VM，别让页面空白。
                if (_mainViewMode == "bench") EnsureBenchVm();
            }
            // 电费按「启动以来」积分：会话一开就让监控 VM 起表，用户没打开监控页也要有读数。
            if (run.State is RunState.Starting or RunState.Running) EnsureMonitorVm();
            else StopProbe();
            UpdateRunState();
        });

    private void OnLogTimerTick(object? sender, EventArgs e)
    {
        // INV 4：dirty flag + 80ms 批量刷新 + 2000 行上限每次裁 200 行。
        if (Interlocked.Exchange(ref _logPending, 0) == 0) return;
        try { FlushOutput(); }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private void OnMetricsTimerTick(object? sender, EventArgs e)
    {
        try { UpdateMetrics(); }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private void FlushOutput()
    {
        var snapshot = _launch.Output.Snapshot();
        if (snapshot.RunId <= 0) return;
        var entries = _launch.Output.EntriesAfter(snapshot.RunId, _displayCursor);
        var appended = false;
        var trimmed = false;
        foreach (var entry in entries)
        {
            _displayCursor = entry.Seq;
            if (!PassFilter(entry.Level)) continue;
            AppendVisible(entry);
            appended = true;
        }

        while (LogLines.Count > MaxUiLogLines)
        {
            var n = Math.Min(LogTrimChunk, LogLines.Count - MaxUiLogLines);
            for (var i = 0; i < n; i++)
            {
                var first = LogLines[0];
                if (first.Level == EngineLogLevel.Warn) _visibleWarn--;
                else if (first.Level == EngineLogLevel.Error) { _visibleError--; _trimmedErrors = true; }
                LogLines.RemoveAt(0);
            }
        }
        if (appended || trimmed) UpdateLogSummary();
        if (appended) ScrollRequested?.Invoke();
    }

    private bool PassFilter(EngineLogLevel level) => LogFilter switch
    {
        1 => level is EngineLogLevel.Warn or EngineLogLevel.Error,
        2 => level == EngineLogLevel.Error,
        _ => true,
    };

    private void AppendVisible(EngineLogEntry entry)
    {
        if (entry.Level == EngineLogLevel.Warn) _visibleWarn++;
        else if (entry.Level == EngineLogLevel.Error) _visibleError++;
        LogLines.Add(new LogLineVm(entry.Text, SemanticBrushes.Log(entry.Level), entry.Level));
    }

    private void RebuildLogFromHistory()
    {
        LogLines.Clear();
        _trimmedErrors = false;
        RefreshLogProjection();
        var snap = _launch.Output.Snapshot();
        if (snap.RunId <= 0) return;
        _displayCursor = Math.Max(0, _displayStartSeq - 1);
        Interlocked.Exchange(ref _logPending, 1);
    }

    private void ResetLogView()
    {
        LogLines.Clear();
        _trimmedErrors = false;
        RefreshLogProjection();
        var snap = _launch.Output.Snapshot();
        _displayStartSeq = snap.FirstSeq;
        _displayCursor = Math.Max(0, _displayStartSeq - 1);
        Interlocked.Exchange(ref _logPending, 1);
    }

    private void ClearLog()
    {
        var snap = _launch.Output.Snapshot();
        _displayStartSeq = snap.LastSeq;
        _displayCursor = snap.LastSeq;
        LogLines.Clear();
        _trimmedErrors = false;
        RefreshLogProjection();
    }

    /// <summary>整表重算（清空 / 换过滤档 / 重建历史时用）；flush 热路径只走 UpdateLogSummary。</summary>
    private void RefreshLogProjection()
    {
        _visibleWarn = 0;
        _visibleError = 0;
        foreach (var line in LogLines)
        {
            if (line.Level == EngineLogLevel.Warn) _visibleWarn++;
            else if (line.Level == EngineLogLevel.Error) _visibleError++;
        }
        UpdateLogSummary();
    }

    private void UpdateLogSummary()
    {
        SessionWarningCount = _visibleWarn;
        SessionErrorCount = _visibleError;
        SessionLogSummary = $"{_visibleWarn} 警告 · {_visibleError} 错误";
        HasLogLines = LogLines.Count > 0;
    }

    // ---------- 最近使用 ----------

    private void RememberRecent()
    {
        if (_selEngine is null || _selModel is null) return;
        var engine = _selEngine.Name;
        var model = CurrentModelKey();
        var preset = CurrentParamTier();
        _ui.Recents.RemoveAll(r => r.Engine == engine && r.Model == model && r.Preset == preset);
        _ui.Recents.Insert(0, new UiState.Recent { Engine = engine, Model = model, Preset = preset });
        while (_ui.Recents.Count > 5) _ui.Recents.RemoveAt(_ui.Recents.Count - 1);
        _ui.Save(_cfg.AppRoot);
        RefreshRecents();
    }

    private void RefreshRecents()
    {
        Recents.Clear();
        foreach (var r in _ui.Recents)
        {
            var engine = _engines.FirstOrDefault(e => e.Name == r.Engine)?.Display ?? r.Engine;
            var model = Path.GetFileName(r.Model);
            Recents.Add(new RecentChoice($"{engine} · {model} · {r.Preset}",
                new RelayCommand(_ => ApplyRecent(r))));
        }
        Raise(nameof(HasRecents));
    }

    private void ApplyRecent(UiState.Recent recent)
    {
        if (!RestoreSelection(recent.Engine, recent.Model))
        {
            SetStatus("最近项已失效（引擎/模型不在当前配置中）", true);
            return;
        }
        var index = 0;
        if (recent.Preset != "默认" && recent.Preset != "配置内参数" && recent.Preset != "引擎默认")
        {
            for (var i = 0; i < Presets.Count; i++)
                if (string.Equals(Presets[i].Tag, recent.Preset, StringComparison.OrdinalIgnoreCase)) { index = i; break; }
        }
        SelectedPresetIndex = index;
        CurrentPresetLabel = index < Presets.Count ? Presets[index].Label : "默认";
    }

    // ---------- 收尾能力（AV-06）----------

    private async Task OpenEnvironmentAsync()
    {
        if (_selModel is null) { SetStatus("请先选择模型"); return; }
        var read = _cfg.ReadModelEnv(_selModel.Path);
        if (read.Diagnostics.Count > 0) SetStatus(read.Diagnostics[0].Message, true);

        var edited = await _dialogs.EditEnvironmentAsync(_selModel.Display, read.Environment);
        if (edited is null) return;

        var saved = _cfg.SaveModelEnv(_selModel.Path, edited);
        if (!saved.Success)
        {
            var why = saved.Diagnostics.FirstOrDefault()?.Message ?? "未知错误";
            SetStatus("保存失败：" + why, true);
            await _dialogs.ShowAsync("保存失败", why, "保存环境变量时发生错误。",
                new[] { new DialogAction("确定", "ok", ButtonVariant.Danger) });
            return;
        }
        UpdateParamCard();
        SetStatus($"已保存「{_selModel.Display}」的环境变量（{edited.Count} 条）");
        if (saved.MigrationNotice is { } notice)
            await _dialogs.ShowAsync("环境变量已迁移", notice.Message,
                "旧位置的环境变量已迁移到 runtime-overrides.json，config.json 保持不变。",
                new[] { new DialogAction("确定", "ok", ButtonVariant.Primary) });
    }

    private async Task OpenParamFileAsync()
    {
        if (_selModel is null) { SetStatus("请先选择模型"); return; }
        if (_selEngine?.ModelIsConfigFile == true) { OpenFile(_selModel.Path, "参数文件"); return; }

        var want = _selModel.ParamPath;
        if (!File.Exists(want))
        {
            SetStatus("该模型没有同名参数文件", true);
            var message = $"模型「{_selModel.Display}」没有同名参数文件，启动时将使用引擎默认参数。\n\n" +
                          $"如需自定义参数，请在该目录下新建：\n{Path.GetFileName(want)}\n\n是否打开所在文件夹？";
            if (await _dialogs.ConfirmAsync("无参数文件", message, "打开文件夹", "取消"))
                OpenFolder(Path.GetDirectoryName(want) ?? CatalogModelDir);
            return;
        }
        OpenFile(CurrentParamPath(), "参数文件");
    }

    private void OpenConfigFile()
    {
        var path = Path.Combine(_cfg.AppRoot, "config.json");
        if (!File.Exists(path))
        {
            SetStatus("配置文件不存在：" + path, true);
            _ = _dialogs.ShowAsync("配置文件不存在",
                $"未在程序根目录找到 config.json：\n{path}\n\n可从 config.json.example 复制一份后修改。",
                string.Empty, new[] { new DialogAction("确定", "ok", ButtonVariant.Danger) });
            return;
        }
        if (OpenFile(path, "配置文件")) SetStatus("已打开配置文件");
    }

    /// <summary>目录设置：改动只写 runtime-overrides.json；应用后重新扫描一次让三页一起换目录。</summary>
    private async Task EditDirectoriesAsync()
    {
        if (IsRunning || IsStarting)
        {
            SetStatus("服务运行中不能改目录，请先停止服务", true);
            return;
        }

        var applied = _cfg.GetDirectoryOverrides();
        var result = await _dialogs.EditDirectoriesAsync(new DirectoryEditRequest(
            CatalogEngineDir, CatalogModelDir,
            applied.EngineDir is not null, applied.ModelDir is not null));
        if (result is null) return;

        var next = applied.Clone();
        if (result.ResetOverrides)
        {
            next = new DirectoryOverrides();
        }
        else
        {
            next.EngineDir = KeepOrOverride(applied.EngineDir, result.EngineDir, CatalogEngineDir);
            next.ModelDir = KeepOrOverride(applied.ModelDir, result.ModelDir, CatalogModelDir);
        }

        if (!_cfg.SaveDirectoryOverrides(next, out var error))
        {
            SetStatus("目录保存失败：" + error, true);
            _ = _dialogs.ShowAsync("保存失败", error ?? "未知原因", "runtime-overrides.json 写入失败。",
                new[] { new DialogAction("确定", "ok", ButtonVariant.Danger) });
            return;
        }

        SetStatus(result.ResetOverrides ? "已恢复 config.json 的目录，正在重新扫描" : "目录已更新，正在重新扫描");
        RefreshAll();
    }

    /// <summary>电费设置：单价与币种是用户偏好（ui-state.json），存盘后监控页下一帧就按新价算。</summary>
    private async Task EditElectricityAsync()
    {
        var current = _ui.Electricity ??= new UiState.ElectricityRate();
        var result = await _dialogs.EditElectricityAsync(
            new ElectricityEditRequest(current.PricePerKwh, current.Currency));
        if (result is null) return;

        current.PricePerKwh = result.PricePerKwh;
        current.Currency = result.Currency;
        _ui.Save(_cfg.AppRoot);
        SetStatus(result.PricePerKwh > 0
            ? "电费单价已设为每度 " + result.PricePerKwh.ToString("0.####")
            : "电费已关闭（单价为 0）");
    }

    /// <summary>没改的项保持原覆盖状态；改了才写成覆盖（清覆盖只走「恢复配置值」）。</summary>
    private static string? KeepOrOverride(string? current, string picked, string effective) =>
        string.Equals(picked.TrimEnd('\\', '/'), effective.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)
            ? current
            : picked;

    private void OpenWeb()
    {
        if (!_launch.IsRunning) { SetStatus("请先启动服务再打开网页对话"); return; }
        var plan = _launch.CurrentRun?.Plan;
        var endpoint = plan?.Endpoint;
        if (endpoint is null) { SetStatus("启动参数里没有 --host/--port，无法确定网页地址", true); return; }
        if (plan?.Capabilities.WebUiEnabled != true)
        {
            SetStatus("该引擎未声明网页对话能力", true);
            return;
        }
        var url = endpoint.Value.WebUiUrl(plan.Capabilities.WebUiPath);
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            SetStatus($"已打开网页对话（{url}）");
        }
        catch (Exception ex) { SetStatus($"打不开浏览器：{ex.Message}", true); }
    }

    /// <summary>
    /// 测速页的 VM：有会话就绑那个会话；没有会话也按当前选择的引擎/模型建一份「预览」VM，
    /// 让档位、选项、结果面板都画出来 —— 只有页内「开始测速」不可用（<c>BenchViewModel.CanStart</c> 判 RunId）。
    /// </summary>
    private BenchViewModel? EnsureBenchVm()
    {
        var run = _launch.CurrentRun;
        var plan = run?.Plan;
        if (plan is null || plan.Endpoint is null)
        {
            // 没在跑：拿准备页那份「启动命令预览」的同一份计划，未启动也带 Endpoint 与指纹。
            plan = BuildCurrentPlan();
            if (plan is null) return null;   // 连引擎/模型都没选，页面保留兜底文案
        }
        var runId = run?.RunId ?? 0;
        var key = runId + "|" + plan.LaunchFingerprint;
        if (_benchVm is not null && _benchVm.PlanKey == key) return _benchVm;

        if (_benchVm is not null)
        {
            try { _benchVm.Dispose(); } catch { }
        }
        var vm = new BenchViewModel(_cfg, _launch, _notifications, _dialogs,
            runId, plan, () => _monitorVm?.SensorSnapshot());
        if (Owner is Visual owner) vm.Attach(owner);
        BenchVm = vm;
        return vm;
    }

    /// <summary>EM-01：监控页与独立壳共用单实例 VM；没有引擎会话也能看。</summary>
    private MonitorViewModel EnsureMonitorVm()
    {
        if (_monitorVm is not null) return _monitorVm;
        var vm = new MonitorViewModel(_launch, _ui, _cfg.AppRoot, _notifications, BuildCurrentPlan());
        MonitorVm = vm;
        return vm;
    }

    /// <summary>EM-01：可选独立监控壳；关掉它只 Detach，主窗监控页不受影响。</summary>
    private void OpenMonitorWindow()
    {
        try
        {
            var vm = EnsureMonitorVm();
            if (_monitorWindow is not null)
            {
                _monitorWindow.Activate();
                return;
            }
            var owner = TopLevel.GetTopLevel(Owner) as Window;
            var window = new MonitorWindow(vm, _ui);
            _monitorWindow = window;
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_monitorWindow, window)) _monitorWindow = null;
            };
            if (owner is not null) window.Show(owner); else window.Show();
        }
        catch (Exception ex)
        {
            SetStatus($"打不开监控窗：{ex.Message}", true);
        }
    }

    /// <summary>测速还在跑时，主窗退出 / 停止引擎前都要先确认。</summary>
    internal bool BenchRunning => _benchVm is { IsRunning: true };

    internal Task<bool> ConfirmBenchCloseAsync()
        => _benchVm is { IsRunning: true } ? _benchVm.ConfirmCloseAsync() : Task.FromResult(true);

    private async Task ExportLogAsync()
    {
        var lines = LogLines.Select(l => l.Text).ToList();
        if (lines.Count == 0) { SetStatus("日志为空，无可导出"); return; }

        var top = Owner is null ? null : TopLevel.GetTopLevel(Owner);
        var provider = top?.StorageProvider;
        if (provider is null) { SetStatus("导出失败：无法打开文件选择器", true); return; }

        var logsDir = Path.Combine(_cfg.AppRoot, "logs");
        var folder = Directory.Exists(logsDir)
            ? await provider.TryGetFolderFromPathAsync(logsDir)
            : null;
        var file = await provider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "导出运行日志",
            SuggestedFileName = $"llm-launcher-log-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
            DefaultExtension = ".txt",
            SuggestedStartLocation = folder,
        });
        if (file is null) return;
        var path = file.TryGetLocalPath();
        if (path is null) { SetStatus("导出失败：无法写入该位置", true); return; }
        try
        {
            File.WriteAllText(path, string.Join(Environment.NewLine, lines), new UTF8Encoding(false));
            SetStatus("已导出日志：" + path);
        }
        catch (Exception ex) { SetStatus("导出失败：" + ex.Message, true); }
    }

    private async Task ShowConfigWarningsAsync()
    {
        if (_warnCount == 0) return;
        // 一条一段：拼成一行的长句在弹窗里会被截断，读不全。
        var body = new StackPanel { Spacing = 8 };
        foreach (var line in _warnLines)
        {
            var text = new TextBlock { Text = "· " + line, TextWrapping = TextWrapping.Wrap };
            text.Classes.Add("body");
            body.Children.Add(text);
        }
        await _dialogs.ShowAsync($"{_warnCount} 项配置警告", body, "请检查 config.json 的路径与引擎声明。",
            new[] { new DialogAction("确定", "ok", ButtonVariant.Primary) });
    }

    private bool OpenFile(string path, string kind)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            SetStatus("打开失败：" + ex.Message, true);
            _ = _dialogs.ShowAsync("打开失败", $"无法打开{kind}：{path}\n{ex.Message}",
                string.Empty, new[] { new DialogAction("确定", "ok", ButtonVariant.Danger) });
            return false;
        }
    }

    private void OpenFolder(string dir)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SetStatus("打开失败：" + ex.Message, true);
            _ = _dialogs.ShowAsync("打开失败", $"无法打开文件夹：{dir}\n{ex.Message}",
                string.Empty, new[] { new DialogAction("确定", "ok", ButtonVariant.Danger) });
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_disposeGate)
        {
            _disposeTask ??= DisposeCoreAsync();
            return new ValueTask(_disposeTask);
        }
    }

    public void Dispose()
        => DisposeAsync().AsTask().GetAwaiter().GetResult();

    private async Task DisposeCoreAsync()
    {
        if (!BeginDispose()) return;
        try
        {
            StopResult result;
            try
            {
                result = await _launch.StopAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                result = new StopResult(false, true, null, ex.Message);
            }

            if (!result.Success)
            {
                _logFile.Write("# shutdown stop failed: " + (result.Error ?? "process still running"));
                try
                {
                    var retry = _launch.Stop();
                    if (!retry.Success)
                        _logFile.Write("# shutdown retry failed: " + (retry.Error ?? "process still running"));
                }
                catch (Exception ex)
                {
                    _logFile.Write("# shutdown retry exception: " + ex.Message);
                }
            }
        }
        finally
        {
            FinishDispose();
        }
    }

    private bool BeginDispose()
    {
        if (_disposed) return false;
        _closing = true;
        _disposed = true;
        CancelRefresh();
        StopProbe();
        try { _logTimer.Stop(); } catch (ObjectDisposedException) { }
        try { _metricsTimer.Stop(); } catch (ObjectDisposedException) { }
        // EM-01：VM 归主窗所有，退出时直接 Dispose；独立监控壳只 Detach（它的 Closed 负责存几何）。
        try { _monitorWindow?.Close(); } catch { }
        try { _benchVm?.Dispose(); } catch { }
        try { _monitorVm?.Dispose(); } catch { }
        return true;
    }

    private void FinishDispose()
    {
        try { _logFile.Dispose(); }
        finally
        {
            try { _launch.Output.LineAdded -= OnOutputLineAdded; } catch { }
            try { _launch.Output.SessionChanged -= OnOutputSessionChanged; } catch { }
            try { _launch.Exited -= OnEngineExited; } catch { }
            try { _launch.RunChanged -= OnRunChanged; } catch { }
        }
    }
}
