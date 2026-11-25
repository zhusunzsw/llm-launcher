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
    public EngineChoice(string name, string display, string format, string detail, ICommand command)
    {
        Name = name;
        Display = display;
        Format = format;
        Detail = detail;
        Command = command;
    }

    public string Name { get; }
    public string Display { get; }
    public string Format { get; }
    public string Detail { get; }
    public ICommand Command { get; }
}

public sealed class PresetChoice
{
    public PresetChoice(string label, string tag, ICommand command)
    {
        Label = label;
        Tag = tag;
        Command = command;
    }

    public string Label { get; }
    public string Tag { get; }
    public ICommand Command { get; }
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

    // AV-07：独立测速窗生命周期（同会话复用 / 换会话 CloseForRecreate）。
    private BenchView? _benchView;
    private BenchViewModel? _benchVm;

    // AV-08：独立监控窗生命周期（同会话复用 / 换会话 CloseForRecreate）。
    private MonitorView? _monitorView;
    private MonitorViewModel? _monitorVm;

    private readonly DispatcherTimer _logTimer;
    private readonly DispatcherTimer _metricsTimer;
    private readonly DispatcherTimer _copyTimer;

    private CatalogSnapshot? _catalog;
    private List<Engine> _engines = new();
    private List<Model> _models = new();
    private Engine? _selEngine;
    private Model? _selModel;
    private Param? _selParam;
    private IReadOnlyList<CatalogDiagnostic> _paramDiagnostics = Array.Empty<CatalogDiagnostic>();
    private IReadOnlyDictionary<string, string> _selectedEnv =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    private readonly List<string> _presetTags = new();
    private readonly Dictionary<string, string> _presetPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _presetPick = new(StringComparer.OrdinalIgnoreCase);
    private bool _presetFilling;

    private long _scanGeneration;
    private CancellationTokenSource? _refreshCts;
    private int _logPending;
    private long _displayCursor;
    private long _displayStartSeq;
    private long _logFileRunId;
    private long _logFileSeq;
    private readonly object _logFileGate = new();
    private bool _stopping;
    private bool _disposed;
    private volatile bool _closing;
    private int _warnCount;
    private string _warnText = string.Empty;
    private RunSnapshot? _runSnapshot;
    private bool _syncingModelKey;
    private bool _applyingRecent;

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

        // INV 6：三个 DispatcherTimer —— 80ms 日志批量、1s 指标刷新、1.2s 复制提示复位。
        _logTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(80), DispatcherPriority.Normal, OnLogTimerTick);
        _metricsTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, OnMetricsTimerTick);
        _copyTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(1200), DispatcherPriority.Normal, OnCopyTimerTick);
        _logTimer.Start();
        _metricsTimer.Start();

        RefreshCommand = new RelayCommand(_ => RefreshAll());
        ToggleEngineListCommand = new RelayCommand(_ => IsEngineListOpen = !IsEngineListOpen);
        SelectEngineCommand = new RelayCommand(p => { if (p is string s) SelectEngine(s); });
        SelectModelCommand = new RelayCommand(p => { if (p is int i) SelectedModelIndex = i; });
        TogglePresetListCommand = new RelayCommand(_ => IsPresetListOpen = !IsPresetListOpen);
        ToggleRecentListCommand = new RelayCommand(_ => IsRecentListOpen = !IsRecentListOpen);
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
        ExportLogCommand = new RelayCommand(_ => _ = ExportLogAsync());
        ShowConfigWarningsCommand = new RelayCommand(_ => _ = ShowConfigWarningsAsync());
        NextErrorCommand = new RelayCommand(_ => NextErrorRequested?.Invoke());
        OpenBenchCommand = new RelayCommand(_ => OpenBench());
        OpenMonitorCommand = new RelayCommand(_ => OpenMonitor());

        // Core 事件全在后台线程触发 —— 订阅统一走 UiPost 回 UI 线程（带关闭 guard）。
        _launch.Output.LineAdded += OnOutputLineAdded;
        _launch.Output.SessionChanged += OnOutputSessionChanged;
        _launch.Exited += OnEngineExited;
        _launch.LogLine += OnLaunchLogLine;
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

    private sealed record RunSnapshot(string Engine, string Model, string Preset, long RunId);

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

    private string _currentEngineFormat = string.Empty;
    public string CurrentEngineFormat
    {
        get => _currentEngineFormat;
        private set => SetProperty(ref _currentEngineFormat, value);
    }

    private bool _isEngineListOpen;
    public bool IsEngineListOpen
    {
        get => _isEngineListOpen;
        set => SetProperty(ref _isEngineListOpen, value);
    }

    private bool _isPresetListOpen;
    public bool IsPresetListOpen
    {
        get => _isPresetListOpen;
        set => SetProperty(ref _isPresetListOpen, value);
    }

    private bool _isRecentListOpen;
    public bool IsRecentListOpen
    {
        get => _isRecentListOpen;
        set => SetProperty(ref _isRecentListOpen, value);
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

    private RecentChoice? _selectedRecentChoice;
    public RecentChoice? SelectedRecentChoice
    {
        get => _selectedRecentChoice;
        set
        {
            if (!SetProperty(ref _selectedRecentChoice, value) || value is null || _applyingRecent) return;
            _applyingRecent = true;
            try
            {
                if (value.Command.CanExecute(null)) value.Command.Execute(null);
            }
            finally
            {
                _applyingRecent = false;
                SetProperty(ref _selectedRecentChoice, null);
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

    private string _paramPreview = string.Empty;
    public string ParamPreview
    {
        get => _paramPreview;
        private set => SetProperty(ref _paramPreview, value);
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

    private string _mainViewMode = "prepare";
    public string MainViewMode
    {
        get => _mainViewMode;
        set
        {
            if (value == "run" && !HasRunSession) return;
            if (!SetProperty(ref _mainViewMode, value)) return;
            Raise(nameof(IsPrepareView));
            Raise(nameof(IsRunView));
        }
    }

    public bool IsPrepareView => MainViewMode == "prepare";
    public bool IsRunView => MainViewMode == "run";

    private bool _hasRunSession;
    public bool HasRunSession
    {
        get => _hasRunSession;
        private set
        {
            if (!SetProperty(ref _hasRunSession, value)) return;
            Raise(nameof(CanSwitchToRun));
        }
    }

    public bool CanSwitchToRun => HasRunSession;

    private bool _hasLogLines;
    public bool HasLogLines
    {
        get => _hasLogLines;
        private set => SetProperty(ref _hasLogLines, value);
    }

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
        private set => SetProperty(ref _sessionWarningCount, value);
    }

    private int _sessionErrorCount;
    public int SessionErrorCount
    {
        get => _sessionErrorCount;
        private set => SetProperty(ref _sessionErrorCount, value);
    }

    private string _runStatusLabel = "未运行";
    public string RunStatusLabel
    {
        get => _runStatusLabel;
        private set => SetProperty(ref _runStatusLabel, value);
    }

    private string _commandTitle = "准备新的本地会话";
    public string CommandTitle
    {
        get => _commandTitle;
        private set => SetProperty(ref _commandTitle, value);
    }

    private string _commandMeta = "选择引擎与模型";
    public string CommandMeta
    {
        get => _commandMeta;
        private set => SetProperty(ref _commandMeta, value);
    }

    private string _runSessionTitle = "尚未启动";
    public string RunSessionTitle
    {
        get => _runSessionTitle;
        private set => SetProperty(ref _runSessionTitle, value);
    }

    private string _runSessionState = "等待启动";
    public string RunSessionState
    {
        get => _runSessionState;
        private set => SetProperty(ref _runSessionState, value);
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

    private string _activeVramValue = "—";
    public string ActiveVramValue
    {
        get => _activeVramValue;
        private set => SetProperty(ref _activeVramValue, value);
    }

    private string _activeUptimeValue = "—";
    public string ActiveUptimeValue
    {
        get => _activeUptimeValue;
        private set => SetProperty(ref _activeUptimeValue, value);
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

    private string _copyButtonText = "复制命令";
    public string CopyButtonText
    {
        get => _copyButtonText;
        private set => SetProperty(ref _copyButtonText, value);
    }

    public ICommand RefreshCommand { get; }
    public ICommand ToggleEngineListCommand { get; }
    public ICommand SelectEngineCommand { get; }
    public ICommand SelectModelCommand { get; }
    public ICommand TogglePresetListCommand { get; }
    public ICommand ToggleRecentListCommand { get; }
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
    public ICommand ExportLogCommand { get; }
    public ICommand ShowConfigWarningsCommand { get; }
    public ICommand NextErrorCommand { get; }
    public ICommand OpenBenchCommand { get; }
    public ICommand OpenMonitorCommand { get; }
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

    private string _vramFreeText = "—";
    public string VramFreeText
    {
        get => _vramFreeText;
        private set => SetProperty(ref _vramFreeText, value);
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
    }

    internal void MarkClosing() => _closing = true;

    // ---------- 扫描 / 选择 ----------

    private async void RefreshAll()
    {
        if (_closing) return;
        var gen = ++_scanGeneration;
        _refreshCts?.Cancel();
        var cts = new CancellationTokenSource();
        _refreshCts = cts;

        var prevEngine = _selEngine?.Name ?? _ui.Engine;
        var prevModel = _selModel is not null
            ? ConfigService.ModelKey(CatalogModelDir, _selModel.Path)
            : _ui.Model;

        try
        {
            var result = await Task.Run(() =>
            {
                cts.Token.ThrowIfCancellationRequested();
                var snapshot = _cfg.LoadSnapshot();
                var catalog = _catalogService.Scan(snapshot.Config, gen, snapshot.Diagnostics, cts.Token);
                return (snapshot, catalog);
            }, cts.Token).ConfigureAwait(true);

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
            cts.Dispose();
            if (ReferenceEquals(_refreshCts, cts)) _refreshCts = null;
        }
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
            EngineChoices.Add(new EngineChoice(e.Name, e.Display, e.ModelFormat, detail, SelectEngineCommand));
        }

        var prevEngine = _selEngine?.Name ?? _ui.Engine;
        var prevModel = _selModel is not null
            ? ConfigService.ModelKey(CatalogModelDir, _selModel.Path)
            : _ui.Model;

        // 先恢复选择（级联 OnEngineChanged/OnModelChanged），再写状态。
        if (!RestoreSelection(prevEngine, prevModel) && _engines.Count > 0)
        {
            SelectedEngineName = _engines[0].Name;
        }
        if (_models.Count > 0 && SelectedModelIndex < 0) SelectedModelIndex = 0;

        _warnCount = snapshot.Diagnostics.Count(d => d.Kind != CatalogDiagnosticKind.Engine);
        _warnText = string.Join("；", snapshot.Diagnostics.Take(3).Select(d => d.Message));
        SetStatus(_engines.Count == 0
            ? $"未加载到引擎 · 配置根 {_cfg.AppRoot}"
            : _warnCount > 0 ? $"配置已加载（{_warnCount} 项警告）" : "配置已加载",
            _engines.Count == 0);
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

    private void SelectEngine(string name)
    {
        IsEngineListOpen = false;
        if (!string.Equals(SelectedEngineName, name, StringComparison.Ordinal)) SelectedEngineName = name;
    }

    private void OnEngineChanged(string name)
    {
        _selEngine = _engines.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
        CurrentEngineDisplay = _selEngine?.Display ?? "未选择";
        CurrentEngineFormat = _selEngine?.ModelFormat ?? string.Empty;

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
        ParamPreview = string.Empty;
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
        _presetTags.Clear();
        _presetPaths.Clear();
        Presets.Add(new PresetChoice("默认", string.Empty,
            new RelayCommand(_ => { if (!_presetFilling) SelectedPresetIndex = 0; IsPresetListOpen = false; })));
        if (_selModel is not null)
        {
            foreach (var tier in _selModel.Presets.OrderBy(t => t.Tag, StringComparer.OrdinalIgnoreCase))
            {
                _presetTags.Add(tier.Tag);
                _presetPaths[tier.Tag] = tier.Path;
                var presetIndex = Presets.Count;
                Presets.Add(new PresetChoice(tier.Tag, tier.Tag,
                    new RelayCommand(_ => { if (!_presetFilling) SelectedPresetIndex = presetIndex; IsPresetListOpen = false; })));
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
            _paramDiagnostics = result.Diagnostics;
        }
        else
        {
            _selParam = null;
            _paramDiagnostics = Array.Empty<CatalogDiagnostic>();
        }
        UpdateParamCard();
    }

    private void UpdateParamCard()
    {
        var sb = new StringBuilder();
        var plan = BuildCurrentPlan();
        LaunchCommandText = plan?.DisplayCommand ?? string.Empty;
        if (plan is not null)
        {
            sb.AppendLine("将执行: " + plan.DisplayCommand);
            if (_launch.IsRunning && _launch.CurrentRun?.Plan is { } running &&
                _selModel is not null && running.ModelDisplay != _selModel.Display)
                sb.AppendLine("（重启后生效，当前运行的是另一个模型）");
        }

        if (_selModel is not null)
        {
            var envRead = _cfg.ReadModelEnv(_selModel.Path);
            _selectedEnv = envRead.Environment;
            sb.AppendLine($"模型: {_selModel.Display}");
            sb.AppendLine($"大小: {(_selModel.SizeBytes < 0 ? Dash : FormatSize(_selModel.SizeBytes))}");
            sb.AppendLine($"文件: {_selModel.Path}");
            sb.AppendLine($"参数文件: {(_selParam?.HasFile == true ? _selParam.SourceFile : "（无 / 引擎默认）")}");
            sb.AppendLine($"档位: {CurrentParamTier()}");
        }
        else
        {
            sb.AppendLine("未选择模型");
        }

        if (_selParam is not null)
        {
            if (_selParam.Args.Count > 0) sb.AppendLine("参数: " + string.Join(" ", _selParam.Args));
            if (_selParam.Rewritten.Count > 0) sb.AppendLine("重写: " + string.Join(" ", _selParam.Rewritten));
        }

        if (_selectedEnv.Count > 0)
            sb.AppendLine("环境变量: " + string.Join(" ", _selectedEnv.Select(kv => kv.Key + "=" + kv.Value)));
        EmitDiagnostics(sb, _paramDiagnostics);
        ParamPreview = sb.ToString();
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
        EndpointValue = plan?.Endpoint is { } ep ? $"{ep.Host}:{ep.Port}" : "—";
        ParamSourceText = _selEngine?.ModelIsConfigFile == true
            ? "模型配置"
            : _selParam?.HasFile == true ? Path.GetFileName(_selParam.SourceFile) : "引擎默认参数";
        EnvironmentCountText = $"{_selectedEnv.Count} 条";
    }

    private string CurrentContextText()
    {
        if (_selParam is null) return "上下文未声明";
        var args = _selParam.Args;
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

    private static void EmitDiagnostics(StringBuilder sb, IReadOnlyList<CatalogDiagnostic> diagnostics)
    {
        foreach (var d in diagnostics.Take(8)) sb.AppendLine("⚠ " + d.Message);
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

        if (plan.Endpoint is { } endpoint && !LaunchProbe.IsPortFree(endpoint.Host, endpoint.Port))
        {
            var alt = LaunchProbe.FindFreePort(endpoint.Host, endpoint.Port);
            var occupier = LaunchProbe.OccupierOf(endpoint.Port);
            var who = string.IsNullOrEmpty(occupier) ? "未知进程" : occupier;
            var msg = $"端口 {endpoint.Port} 已被 {who} 占用。" +
                      (alt is null ? string.Empty : $"\n建议使用替代端口 {alt}。");
            _ = owner;
            var useAlt = await _dialogs.ConfirmAsync("端口被占用", msg, "使用替代端口", "仍用原端口");
            if (useAlt && alt is int port) plan = BuildCurrentPlan(port) ?? plan;
        }

        var command = plan.DisplayCommand.Length > 400
            ? plan.DisplayCommand[..400] + "…"
            : plan.DisplayCommand;
        var vram = VramBudgetNote();
        var description = "将执行:\n" + command + (string.IsNullOrEmpty(vram) ? string.Empty : "\n\n" + vram);
        if (!await _dialogs.ConfirmAsync("确认启动", description, "启动", "取消")) return;

        HasRunSession = true;
        MainViewMode = "run";
        ClearLog();
        var previousRunId = _launch.Output.Snapshot().RunId;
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

        var attempted = _launch.Output.Snapshot().RunId;
        if (attempted > 0 && attempted != previousRunId) BindLogFile(attempted);

        if (runId > 0)
        {
            // INV 3：测速口径在启动那一刻定格 —— 之后改选模型不影响本次运行的摘要/提示。
            _runSnapshot = new RunSnapshot(
                _selEngine.Display,
                _selModel.Display,
                CurrentParamTier(),
                runId);
            RememberRecent();
            UpdateRunState();
            SetStatus("运行中");
            RequestTray(TrayState.Running);
            Announce("已启动", $"「{_selModel.Display}」正在加载…");
            _ = ProbeReadyAsync(runId);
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

    private void BindLogFile(long runId)
    {
        lock (_logFileGate)
        {
            _logFileRunId = runId;
            _logFileSeq = 0;
        }
    }

    private async Task ProbeReadyAsync(long runId)
    {
        // 每轮都做 RunId guard：旧运行的探测结果绝不能写进新 UI。
        await Task.Run(async () =>
        {
            for (var i = 0; i < 30; i++)
            {
                await Task.Delay(1000).ConfigureAwait(false);
                if (_launch.CurrentRunId != runId || !_launch.IsRunning) return;
                var endpoint = _launch.CurrentRun?.Plan?.Endpoint;
                if (endpoint is null) return;
                var readyHost = endpoint.Value.Host;
                var readyPort = endpoint.Value.Port;
                try
                {
                    using var client = new System.Net.Sockets.TcpClient();
                    var connect = client.ConnectAsync(readyHost, readyPort);
                    if (await Task.WhenAny(connect, Task.Delay(400)) == connect && connect.IsCompletedSuccessfully)
                    {
                        UiPost(() =>
                        {
                            if (_launch.CurrentRunId != runId) return;
                            SetStatus("服务已就绪");
                            RequestTray(TrayState.Running);
                            Announce("服务已就绪", $"{readyHost}:{readyPort} 已可连接");
                        });
                        return;
                    }
                }
                catch { /* 还没起来，下一轮 */ }
            }
            UiPost(() =>
            {
                if (_launch.CurrentRunId != runId) return;
                SetStatus("30 秒未响应", true);
                RequestTray(TrayState.Warning);
            });
        });
    }

    private string VramBudgetNote()
    {
        if (VramBudget() is not { } budget) return string.Empty;
        var (freeMib, needMib) = budget;
        return freeMib >= needMib
            ? $"显存余量 {freeMib / 1024:0.0} GB，模型权重约 {needMib / 1024:0.00} GB"
            : $"⚠ 显存余量仅 {freeMib / 1024:0.0} GB，模型权重约 {needMib / 1024:0.00} GB，可能不足";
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
            CopyButtonText = "已复制 ✓";
            _copyTimer.Stop();
            _copyTimer.Start();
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
        CommandTitle = IsRunning || IsStarting
            ? active?.Plan?.ModelDisplay ?? SelectedModelTitle
            : HasRunSession && _runSnapshot is not null
                ? _runSnapshot.Model
                : "准备新的本地会话";
        CommandMeta = IsRunning || IsStarting
            ? $"{EndpointValue} · {FormatUptime(_launch.Uptime)}"
            : $"{CurrentEngineDisplay} · {(_selModel is null ? "未选择模型" : SelectedModelTitle)}";

        // 运行中显示启动那刻的快照；未运行显示当前选择（INV 3）。
        BottomEngine = "引擎: " + (_runSnapshot is not null && IsRunning ? _runSnapshot.Engine : CurrentEngineDisplay);
        BottomModel = "模型: " + (_runSnapshot is not null && IsRunning
            ? _runSnapshot.Model
            : (_selModel is null ? Dash : Path.GetFileNameWithoutExtension(_selModel.Path)));
        BottomPreset = "档: " + (_runSnapshot is not null && IsRunning
            ? _runSnapshot.Preset
            : CurrentParamTier());

        PortText = plan?.Endpoint is { } ep
            ? $"端口: {ep.Host}:{ep.Port}"
            : "端口: —";
        EndpointValue = plan?.Endpoint is { } endpoint ? $"{endpoint.Host}:{endpoint.Port}" : "—";

        var vram = VramBudgetNote();
        VramText = string.IsNullOrEmpty(vram) ? "显存: —" : vram;
        UpdateVramSummary();

        RunSessionTitle = active?.Plan?.ModelDisplay ?? _runSnapshot?.Model ?? "尚未启动";
        RunSessionState = RunStatusLabel;
        ActiveEndpointValue = EndpointValue;
        ActivePresetValue = active?.Plan?.ParameterTier ?? _runSnapshot?.Preset ?? CurrentParamTier();
        ActiveVramValue = VramFreeText;
        ActiveUptimeValue = FormatUptime(_launch.Uptime);
        SessionRunIdText = active is { RunId: > 0 } ? $"#{active.RunId}" : string.Empty;
        if (!string.IsNullOrEmpty(_logFile.Path))
            LogPathText = "日志写入 " + Path.GetRelativePath(_cfg.AppRoot, _logFile.Path);
        RefreshCanExecute();
    }

    private void UpdateVramSummary()
    {
        if (VramBudget() is not { } budget)
        {
            VramFreeText = "—";
            ShowVramAlert = false;
            return;
        }

        var (freeMib, needMib) = budget;
        var freeGb = freeMib / 1024;
        var needGb = needMib / 1024;
        VramFreeText = $"{freeGb:0.0} GB 可用";
        ShowVramAlert = true;
        if (freeMib >= needMib)
        {
            VramAlertTone = AlertTone.Success;
            VramAlertTitle = "显存预算充足";
            VramAlertDescription = $"模型权重约 {needGb:0.00} GB，当前余量可覆盖。";
        }
        else
        {
            VramAlertTone = AlertTone.Warning;
            VramAlertTitle = "显存可能不足";
            VramAlertDescription = $"模型权重约 {needGb:0.00} GB，可用显存少 {needGb - freeGb:0.0} GB。";
        }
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
        ActiveUptimeValue = FormatUptime(uptime);
        if (running) CommandMeta = $"{ActiveEndpointValue} · {ActiveUptimeValue}";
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
        => UiPost(() =>
        {
            if (_launch.CurrentRunId != entry.RunId) return; // INV 2：旧 RunId 不碰新 UI
            Interlocked.Exchange(ref _logPending, 1);       // INV 4：dirty flag
        });

    private void OnOutputSessionChanged(long runId)
        => UiPost(() =>
        {
            if (_launch.CurrentRunId != runId) return;
            ResetLogView();
        });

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

    private void OnLaunchLogLine(long runId, string text)
        => UiPost(() =>
        {
            if (_launch.CurrentRunId != runId) return;
            AppendVisible(new EngineLogEntry(runId, -1, DateTimeOffset.Now, "[日志] " + text, EngineLogLevel.Info));
            RefreshLogProjection();
            ScrollRequested?.Invoke();
        });

    private void OnRunChanged(ActiveRun run)
        => UiPost(() =>
        {
            if (_launch.CurrentRunId != run.RunId) return;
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

    private void OnCopyTimerTick(object? sender, EventArgs e)
    {
        _copyTimer.Stop();
        try { CopyButtonText = "复制命令"; }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private void FlushOutput()
    {
        var snapshot = _launch.Output.Snapshot();
        if (snapshot.RunId <= 0) return;
        var entries = _launch.Output.EntriesAfter(snapshot.RunId, _displayCursor);
        var appended = false;
        foreach (var entry in entries)
        {
            _displayCursor = entry.Seq;
            if (snapshot.RunId == _logFileRunId)
            {
                lock (_logFileGate)
                {
                    if (entry.Seq > _logFileSeq)
                    {
                        try { _logFile.Write(entry.Text); } catch (ObjectDisposedException) { }
                        _logFileSeq = entry.Seq;
                    }
                }
            }
            if (!PassFilter(entry.Level)) continue;
            AppendVisible(entry);
            appended = true;
        }

        while (LogLines.Count > MaxUiLogLines)
        {
            var n = Math.Min(LogTrimChunk, LogLines.Count - MaxUiLogLines);
            for (var i = 0; i < n; i++) LogLines.RemoveAt(0);
        }
        RefreshLogProjection();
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
        var rgb = LogClassify.ColorFor(entry.Level);
        LogLines.Add(new LogLineVm(entry.Text,
            new SolidColorBrush(Color.FromRgb(rgb.R, rgb.G, rgb.B)), entry.Level));
    }

    private void RebuildLogFromHistory()
    {
        LogLines.Clear();
        RefreshLogProjection();
        var snap = _launch.Output.Snapshot();
        if (snap.RunId <= 0) return;
        _displayCursor = Math.Max(0, _displayStartSeq - 1);
        Interlocked.Exchange(ref _logPending, 1);
    }

    private void ResetLogView()
    {
        LogLines.Clear();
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
        RefreshLogProjection();
    }

    private void RefreshLogProjection()
    {
        SessionWarningCount = LogLines.Count(line => line.Level == EngineLogLevel.Warn);
        SessionErrorCount = LogLines.Count(line => line.Level == EngineLogLevel.Error);
        SessionLogSummary = $"{SessionWarningCount} 警告 · {SessionErrorCount} 错误";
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
    }

    private void ApplyRecent(UiState.Recent recent)
    {
        IsRecentListOpen = false;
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

    private void OpenWeb()
    {
        if (!_launch.IsRunning) { SetStatus("请先启动服务再打开网页对话"); return; }
        var endpoint = _launch.CurrentRun?.Plan?.Endpoint;
        if (endpoint is null) { SetStatus("启动参数里没有 --host/--port，无法确定网页地址", true); return; }
        if (_selEngine?.Capabilities.WebUiEnabled != true)
        {
            SetStatus("该引擎未声明网页对话能力", true);
            return;
        }
        var url = LaunchProbe.WebUiUrl(endpoint.Value.Host, endpoint.Value.Port,
            _selEngine.Capabilities.WebUiPath);
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            SetStatus($"已打开网页对话（{url}）");
        }
        catch (Exception ex) { SetStatus($"打不开浏览器：{ex.Message}", true); }
    }

    /// <summary>AV-07：从主窗打开独立测速窗；owner 取本窗 TopLevel，关引擎由测速窗订阅 RunChanged 自失效。</summary>
    private void OpenBench()
    {
        var run = _launch.CurrentRun;
        if (run is null || run.Plan is not { } plan || plan.Endpoint is null)
        {
            SetStatus("尚无带网络端点的引擎会话，无法开始测速", true);
            return;
        }
        try
        {
            // 同会话复用旧窗（旧 WinForms MainForm.OnBenchClick 语义）；会话已换则 CloseForRecreate 兜底。
            if (_benchView is not null && _benchVm?.RunId == run.RunId)
            {
                _benchView.Activate();
                return;
            }
            if (_benchView is not null)
            {
                _benchVm?.CloseForRecreate();
                _benchView = null;
                _benchVm = null;
            }
            var vm = new BenchViewModel(_cfg, _launch, _notifications, _dialogs,
                _launch.CurrentRunId, plan);
            var view = new BenchView(vm);
            view.Closed += (_, _) =>
            {
                if (ReferenceEquals(_benchView, view)) { _benchView = null; _benchVm = null; }
            };
            var owner = TopLevel.GetTopLevel(Owner) as Window;
            if (owner is not null) view.Show(owner); else view.Show();
            _benchView = view;
            _benchVm = vm;
        }
        catch (Exception ex) { SetStatus($"打不开测速窗：{ex.Message}", true); }
    }

    /// <summary>AV-08：从主窗打开独立监控窗。无引擎会话也能开（硬件读数有自己的采样线程）；
    /// 同会话复用旧窗，换会话 CloseForRecreate，几何由 App 注入的共享 UiState 的「监控窗」键保存。</summary>
    private void OpenMonitor()
    {
        var runId = _launch.CurrentRun?.RunId ?? 0;
        try
        {
            if (_monitorView is not null && _monitorVm?.RunId == runId)
            {
                _monitorView.Activate();
                return;
            }
            if (_monitorView is not null)
            {
                _monitorVm?.CloseForRecreate();
                _monitorView = null;
                _monitorVm = null;
            }
            var vm = new MonitorViewModel(_launch, _ui, _cfg.AppRoot, _notifications);
            var view = new MonitorView(vm, _ui);
            view.Closed += (_, _) =>
            {
                if (ReferenceEquals(_monitorView, view)) { _monitorView = null; _monitorVm = null; }
            };
            var owner = TopLevel.GetTopLevel(Owner) as Window;
            if (owner is not null) view.Show(owner); else view.Show();
            _monitorView = view;
            _monitorVm = vm;
        }
        catch (Exception ex) { SetStatus($"打不开监控窗：{ex.Message}", true); }
    }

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
        await _dialogs.ShowAsync($"{_warnCount} 项配置警告", _warnText, "请检查 config.json 的路径与引擎声明。",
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
        try { _refreshCts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _logTimer.Stop(); } catch (ObjectDisposedException) { }
        try { _metricsTimer.Stop(); } catch (ObjectDisposedException) { }
        try { _copyTimer.Stop(); } catch (ObjectDisposedException) { }
        // AV-08：附属窗先关，让各自的 Closed 处理器保存几何并 Dispose 采样器；不把 LHM 的 Computer 留给进程退出。
        try { _monitorVm?.CloseForRecreate(); } catch { }
        try { _benchVm?.CloseForRecreate(); } catch { }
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
