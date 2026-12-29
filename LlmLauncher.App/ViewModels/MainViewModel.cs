using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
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
    public RecentChoice(string label, string tooltip, bool isAvailable, bool isCurrent, ICommand command)
    {
        Label = label;
        ToolTip = tooltip;
        IsAvailable = isAvailable;
        IsCurrent = isCurrent;
        Command = command;
    }

    public string Label { get; }
    public string ToolTip { get; }
    public bool IsAvailable { get; }
    public bool IsCurrent { get; }
    public ICommand Command { get; }
}

/// <summary>启动摘要里的一条提示：短标题 + 一句原因 + 一个行动链接。</summary>
public sealed class SummaryIssue
{
    public SummaryIssue(string title, string detail, string actionText, ICommand actionCommand)
    {
        Title = title;
        Detail = detail;
        ActionText = actionText;
        ActionCommand = actionCommand;
    }

    public string Title { get; }
    public string Detail { get; }
    public string ActionText { get; }
    public ICommand ActionCommand { get; }
}

public sealed class ModelCard : ObservableObject
{
    private readonly Action<ModelCard>? _onSelected;
    private bool _isSelected;

    public ModelCard(string key, string title, string meta, string tip, Action<ModelCard>? onSelected = null)
    {
        Key = key;
        Title = title;
        Meta = meta;
        Tip = tip;
        _onSelected = onSelected;
    }

    public string Key { get; }
    public string Title { get; }
    public string Meta { get; }
    public string Tip { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (!SetProperty(ref _isSelected, value)) return;
            if (value) _onSelected?.Invoke(this);
        }
    }

    internal void SetSelectedQuiet(bool value)
        => SetProperty(ref _isSelected, value, nameof(IsSelected));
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
public sealed partial class MainViewModel : ObservableObject, IDisposable, IAsyncDisposable
{
    private const string Dash = "—";
    private static readonly TimeSpan MetricStaleAfter = TimeSpan.FromSeconds(6);

    private readonly ConfigService _cfg;
    private readonly CatalogService _catalogService;
    private readonly ParamService _ps;
    private readonly ParamImportService _paramImport;
    private readonly LauncherService _launch;
    private readonly UiState _ui;
    private readonly LogFile _logFile;
    private readonly SoftwareLog _softwareLog;
    private readonly IDialogService _dialogs;
    private readonly INotificationService _notifications;
    private LoggingConfig _loggingConfig;
    private bool _logFileEnded;
    private bool _engineLogDegraded;
    private bool _softwareLogDegraded;
    private int _lastConfigDiagnosticCount = -1;
    private readonly object _disposeGate = new();
    private Task? _disposeTask;
    private Task? _monitorDisposeTask;

    // EM-01：测速与监控都是主窗内页面。测速 VM 按 RunId 缓存（换会话先 Dispose）；
    // 监控 VM 单实例——主窗页面与可选的独立监控壳共用同一份采样计数。
    private BenchViewModel? _benchVm;
    private MonitorViewModel? _monitorVm;
    private MonitorWindow? _monitorWindow;
    private bool _monitorStandaloneOpen;

    private readonly DispatcherTimer _logTimer;
    private readonly DispatcherTimer _metricsTimer;
    private readonly DispatcherTimer _copyFeedbackTimer;

    private CatalogSnapshot? _catalog;
    private List<Engine> _engines = new();
    private List<Model> _models = new();
    private Engine? _selEngine;
    private Model? _selModel;
    private Param? _selParam;
    private IReadOnlyDictionary<string, string> _selectedEnv =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, string> _presetPick = new(StringComparer.OrdinalIgnoreCase);
    private bool _presetFilling;

    private long _scanGeneration;
    private CancellationTokenSource? _refreshCts;
    private CancellationTokenSource? _probeCts;
    private readonly LogFeed _logFeed = new();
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
    private IReadOnlyList<CatalogDiagnostic> _paramDiagnostics = Array.Empty<CatalogDiagnostic>();
    private bool _vramShortage;
    private string _vramShortageDetail = string.Empty;

    public MainViewModel(
        ConfigService cfg,
        CatalogService catalogService,
        ParamService ps,
        ParamImportService paramImport,
        LauncherService launch,
        UiState ui,
        LogFile logFile,
        SoftwareLog softwareLog,
        IDialogService dialogs,
        INotificationService notifications)
    {
        _cfg = cfg;
        _catalogService = catalogService;
        _ps = ps;
        _paramImport = paramImport;
        _launch = launch;
        _ui = ui;
        _logFile = logFile;
        _softwareLog = softwareLog;
        _dialogs = dialogs;
        _notifications = notifications;
        _loggingConfig = _cfg.GetLoggingSettings();
        // App 在注入前已 Configure；这里不再重复创建软件日志会话。
        _softwareLog.HealthChanged += OnSoftwareLogHealthChanged;
        _logFile.HealthChanged += OnEngineLogHealthChanged;
        UpdateLogPathText();

        // INV 6：80ms 日志批量、1s 指标刷新。
        _logTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(80), DispatcherPriority.Normal, OnLogTimerTick);
        _metricsTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, OnMetricsTimerTick);
        _copyFeedbackTimer = new DispatcherTimer(TimeSpan.FromSeconds(1.6), DispatcherPriority.Normal, OnCopyFeedbackTick);
        _logTimer.Start();
        _metricsTimer.Start();

        RefreshCommand = new RelayCommand(_ => RefreshAll());
        StartCommand = new RelayCommand(_ => _ = StartAsync());
        StopCommand = new RelayCommand(_ => _ = StopAsync());
        CopyCommand = new RelayCommand(_ => _ = CopyCommandLineAsync());
        FocusParamCommand = new RelayCommand(_ => FocusParamRequested?.Invoke());
        ToggleSummaryDetailsCommand = new RelayCommand(_ => IsSummaryDetailsOpen = !IsSummaryDetailsOpen);
        ShowSummaryDetailsCommand = new RelayCommand(_ => IsSummaryDetailsOpen = true);
        ClearLogCommand = new RelayCommand(_ => ClearLog());
        ToggleAutoScrollCommand = new RelayCommand(_ => AutoScroll = !AutoScroll);
        OpenEnvironmentCommand = new RelayCommand(_ => _ = OpenEnvironmentAsync());
        ImportParamTxtCommand = new RelayCommand(_ => _ = ImportParamTxtAsync());
        ToggleParamEditorCommand = new RelayCommand(_ => _ = ToggleParamEditorAsync());
        SaveParamDraftCommand = new RelayCommand(_ => _ = SaveParamDraftAsync());
        CancelParamDraftCommand = new RelayCommand(_ => CancelParamDraft());
        AddParamLineCommand = new RelayCommand(_ => AddParamLine());
        RemoveParamLineCommand = new RelayCommand(p => RemoveParamLine(p as ParamLine));
        RestoreDefaultParamDraftCommand = new RelayCommand(_ => RestoreDefaultParamDraft());
        OpenConfigFileCommand = new RelayCommand(_ => OpenConfigFile());
        OpenWebCommand = new RelayCommand(_ => OpenWeb());
        OpenLogsCommand = new RelayCommand(_ => OpenLogFolderSafe());
        OpenModelDirCommand = new RelayCommand(_ => _ = OpenConfiguredDirectoryAsync(CatalogModelDir));
        OpenEngineDirCommand = new RelayCommand(_ => _ = OpenConfiguredDirectoryAsync(CatalogEngineDir));
        EditDirectoriesCommand = new RelayCommand(_ => _ = EditDirectoriesAsync());
        AddEngineCommand = new RelayCommand(_ => _ = AddEngineAsync());
        EditCurrentEngineCommand = new RelayCommand(_ => _ = EditCurrentEngineAsync());
        DeleteCurrentEngineCommand = new RelayCommand(_ => _ = DeleteCurrentEngineAsync());
        ImportModelCommand = new RelayCommand(_ => _ = ImportModelAsync());
        CancelImportCommand = new RelayCommand(_ => _importCts?.Cancel());
        EditElectricityCommand = new RelayCommand(_ => _ = EditElectricityAsync());
        EditLoggingSettingsCommand = new RelayCommand(_ => _ = EditLoggingSettingsAsync());
        ExportLogCommand = new RelayCommand(_ => _ = ExportLogAsync());
        ShowConfigWarningsCommand = new RelayCommand(_ => _ = ShowConfigWarningsAsync());
        NextErrorCommand = new RelayCommand(_ => NextErrorRequested?.Invoke());
        OpenMonitorWindowCommand = new RelayCommand(_ => OpenMonitorWindow());
        ToggleRailCommand = new RelayCommand(_ => IsRailExpanded = !IsRailExpanded);
        // 左侧栏的五个页签：统一一个带参数的切换命令，避免为每档各写一条。
        SwitchModeCommand = new RelayCommand(p =>
        {
            if (p is string mode) MainViewMode = mode;
        });
        InitializeFavorites();
        // 参数编辑器标题里的项数跟着草稿行数走（打开/添加/删除/恢复默认都会变）。
        ParamLines.CollectionChanged += (_, _) =>
        {
            RefreshParamLineIndexes();
            Raise(nameof(ParamEditorHeaderText));
        };
        RefreshParamLineIndexes();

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
            if (string.Equals(_selectedEngineName, value, StringComparison.Ordinal) &&
                string.Equals(_selEngine?.Name, value, StringComparison.OrdinalIgnoreCase)) return;
            if (!_applyingParamSwitch && HasUnsavedParamDraft)
            {
                Raise(nameof(SelectedEngineName));
                Raise(nameof(SelectedEngineIndex));
                _ = ConfirmDraftBeforeSwitchAsync(() => { ApplyEngineName(value); return Task.CompletedTask; });
                return;
            }
            ApplyEngineName(value);
        }
    }

    private void ApplyEngineName(string value)
    {
        if (string.Equals(_selectedEngineName, value, StringComparison.Ordinal) &&
            string.Equals(_selEngine?.Name, value, StringComparison.OrdinalIgnoreCase)) return;
        _selectedEngineName = value;
        Raise(nameof(SelectedEngineName));
        Raise(nameof(SelectedEngineIndex));
        OnEngineChanged(value);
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
        set
        {
            if (_selectedModelIndex == value) return;
            if (!_applyingParamSwitch && HasUnsavedParamDraft)
            {
                Raise(nameof(SelectedModelIndex));
                Raise(nameof(SelectedModelKey));
                _ = ConfirmDraftBeforeSwitchAsync(() => { ApplyModelIndex(value); return Task.CompletedTask; });
                return;
            }
            ApplyModelIndex(value);
        }
    }

    private void ApplyModelIndex(int index)
    {
        if (_selectedModelIndex == index) return;
        _selectedModelIndex = index;
        Raise(nameof(SelectedModelIndex));
        OnModelChanged(index);
    }

    private string _selectedModelKey = string.Empty;
    public string SelectedModelKey
    {
        get => _selectedModelKey;
        set
        {
            if (string.Equals(_selectedModelKey, value, StringComparison.Ordinal)) return;
            if (_syncingModelKey)
            {
                _selectedModelKey = value;
                Raise(nameof(SelectedModelKey));
                return;
            }
            if (!_applyingParamSwitch && HasUnsavedParamDraft)
            {
                Raise(nameof(SelectedModelKey));
                Raise(nameof(SelectedModelIndex));
                _ = ConfirmDraftBeforeSwitchAsync(() => { ApplyModelKey(value); return Task.CompletedTask; });
                return;
            }
            ApplyModelKey(value);
        }
    }

    private void ApplyModelKey(string value)
    {
        _selectedModelKey = value;
        Raise(nameof(SelectedModelKey));
        for (var i = 0; i < Cards.Count; i++)
        {
            if (!string.Equals(Cards[i].Key, value, StringComparison.OrdinalIgnoreCase)) continue;
            ApplyModelIndex(i);
            break;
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
            if (_selectedPresetIndex == value) return;
            if (!_applyingParamSwitch && HasUnsavedParamDraft)
            {
                Raise(nameof(SelectedPresetIndex));
                _ = ConfirmDraftBeforeSwitchAsync(() => { ApplyPresetIndex(value); return Task.CompletedTask; });
                return;
            }
            ApplyPresetIndex(value);
        }
    }

    private void ApplyPresetIndex(int value)
    {
        _selectedPresetIndex = value;
        Raise(nameof(SelectedPresetIndex));
        if (_selModel is null) return;
        // 同源：预设切换立刻记下并重载，保证「预览 = 执行」。
        _presetPick[CurrentModelKey()] = CurrentParamTag() ?? string.Empty;
        ReloadParam(); // INV 1a：选模型/切档后重读参数
    }

    private string _currentPresetLabel = "默认";
    public string CurrentPresetLabel
    {
        get => _currentPresetLabel;
        private set => SetProperty(ref _currentPresetLabel, value);
    }

    private string _copyCommandText = "复制启动命令";
    public string CopyCommandText
    {
        get => _copyCommandText;
        private set => SetProperty(ref _copyCommandText, value);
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

    private string _bottomEngine = "—";
    public string BottomEngine { get => _bottomEngine; private set => SetProperty(ref _bottomEngine, value); }
    private string _bottomModel = "—";
    public string BottomModel { get => _bottomModel; private set => SetProperty(ref _bottomModel, value); }
    private string _bottomPreset = "—";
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
    public bool CanEditParam => CanSelectConfiguration && _selEngine is not null && _selModel is not null;
    public bool CanImportModel => CanSelectConfiguration && !IsImporting && _selEngine is not null;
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
            if (_engines.Count == 0) return "尚未添加可用引擎：请点「添加引擎」或设置引擎目录";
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
            Raise(nameof(IsTestView));
        }
    }

    public bool IsPrepareView => MainViewMode == "prepare";
    public bool IsRunView => MainViewMode == "run";
    public bool IsBenchView => MainViewMode == "bench";
    public bool IsMonitorView => MainViewMode == "monitor";
    public bool IsTestView => MainViewMode == "test";
    /// <summary>独立监控壳已开：主窗监控页的「独立窗口」入口据此隐藏，壳关掉再出现。</summary>
    public bool IsMonitorStandaloneOpen { get => _monitorStandaloneOpen; private set => SetProperty(ref _monitorStandaloneOpen, value); }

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
    public bool HasLogLines
    {
        get => _hasLogLines;
        private set => SetProperty(ref _hasLogLines, value);
    }

    private string _logEmptyText = "还没有运行日志";
    public string LogEmptyText
    {
        get => _logEmptyText;
        private set => SetProperty(ref _logEmptyText, value);
    }

    private string _logBufferText = "缓冲 0 / 2,000 行";
    public string LogBufferText
    {
        get => _logBufferText;
        private set => SetProperty(ref _logBufferText, value);
    }

    public string LogFollowFooterText => AutoScroll
        ? "自动跟随最新 · 80 ms 批量刷新"
        : "已暂停自动跟随 · 80 ms 批量刷新";

    /// <summary>本会话的错误是否曾因超过 2000 行窗口被裁掉（IR-04：跳错要能区分「没有」与「已滚出」）。</summary>
    public bool HasTrimmedErrors => _logFeed.TrimmedErrors || _launch.Output.Snapshot().TrimmedErrors > 0;

    /// <summary>P1-9：日志计数徽章只在有告警时出现，有错误才转 Danger。</summary>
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
        private set
        {
            if (SetProperty(ref _runStatusLabel, value)) Raise(nameof(RunStatusFailed));
        }
    }
    public bool RunStatusFailed => RunStatusLabel is "运行失败" or "停止失败";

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
            {
                Raise(nameof(AutoScrollActionText));
                Raise(nameof(LogFollowFooterText));
            }
        }
    }

    public string AutoScrollActionText => AutoScroll ? "暂停跟随" : "跟随日志末尾";

    private int _logFilter;
    public int LogFilter
    {
        get => _logFilter;
        set { if (SetProperty(ref _logFilter, value)) { _logFeed.Filter = value; RebuildLogFromHistory(); } }
    }

    public ICommand RefreshCommand { get; }
    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand CopyCommand { get; }
    public ICommand FocusParamCommand { get; }
    public ICommand ToggleSummaryDetailsCommand { get; }
    public ICommand ShowSummaryDetailsCommand { get; }
    public ICommand ClearLogCommand { get; }
    public ICommand ToggleAutoScrollCommand { get; }
    public ICommand OpenEnvironmentCommand { get; }
    public ICommand ImportParamTxtCommand { get; }
    public ICommand OpenConfigFileCommand { get; }
    public ICommand OpenWebCommand { get; }
    public ICommand OpenLogsCommand { get; }
    /// <summary>模型空态里的出口：直接打开模型目录（路径来自 catalog / config）。</summary>
    public ICommand OpenModelDirCommand { get; }
    public ICommand OpenEngineDirCommand { get; }
    public ICommand EditDirectoriesCommand { get; }
    public ICommand AddEngineCommand { get; }
    public ICommand EditCurrentEngineCommand { get; }
    public ICommand DeleteCurrentEngineCommand { get; }
    public ICommand ImportModelCommand { get; }
    public ICommand CancelImportCommand { get; }

    /// <summary>rail「设置」→「电费设置…」：每千瓦时单价与币种，存 ui-state.json。</summary>
    public ICommand EditElectricityCommand { get; }
    /// <summary>rail「设置」→「日志设置…」：三类日志独立开关与保留策略。</summary>
    public ICommand EditLoggingSettingsCommand { get; }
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
        set
        {
            if (SetProperty(ref _isRailExpanded, value)) Raise(nameof(RailToggleActionText));
        }
    }
    public string RailToggleActionText => IsRailExpanded ? "收起侧栏" : "展开侧栏";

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

    /// <summary>启动摘要里的「调整参数档」：把参数档选择器滚入视野并聚焦。</summary>
    public event Action? FocusParamRequested;

    public event Action? NextErrorRequested;

    /// <summary>通知播报（App 层统一交给 INotificationService）——只在状态确实变化时发。</summary>
    public readonly record struct Announcement(string Title, string Message, NotificationType Type);
    public event Action<Announcement>? Announced;

    /// <summary>托盘状态请求（App 层交给 ITrayIconService，不反写 VM 业务状态）。</summary>
    public event Action<TrayState, string?>? TrayStateChanged;

    /// <summary>托盘启停项的可用性随主窗命令状态同步，未选模型时禁用启动。</summary>
    public event Action<bool, bool>? TrayCommandStateChanged;

    public string ConfigWarningsText => _warnText;
    public int WarningCount => _warnCount;
    public string ConfigWarningsToolTip => _warnCount == 0 ? "没有配置警告" : _warnText;
    public string AppRoot => _cfg.AppRoot;
    public string StateRoot => _cfg.StateRoot;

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

    private string _sessionModelTitle = "未选择模型";
    public string SessionModelTitle
    {
        get => _sessionModelTitle;
        private set => SetProperty(ref _sessionModelTitle, value);
    }

    private string _sessionModelSubtitle = "尚未启动会话";
    public string SessionModelSubtitle
    {
        get => _sessionModelSubtitle;
        private set => SetProperty(ref _sessionModelSubtitle, value);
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

    private string _emptyModelTitle = "没有匹配模型";
    public string EmptyModelTitle
    {
        get => _emptyModelTitle;
        private set => SetProperty(ref _emptyModelTitle, value);
    }

    private string _emptyModelHint = "";
    public string EmptyModelHint
    {
        get => _emptyModelHint;
        private set => SetProperty(ref _emptyModelHint, value);
    }

    private string _emptyModelActionText = string.Empty;
    public string EmptyModelActionText
    {
        get => _emptyModelActionText;
        private set => SetProperty(ref _emptyModelActionText, value);
    }

    private ICommand? _emptyModelActionCommand;
    public ICommand? EmptyModelActionCommand
    {
        get => _emptyModelActionCommand;
        private set
        {
            if (SetProperty(ref _emptyModelActionCommand, value)) Raise(nameof(HasEmptyModelAction));
        }
    }
    public bool HasEmptyModelAction => EmptyModelActionCommand is not null;

    private void RefreshEmptyModelHint()
    {
        EmptyModelActionCommand = null;
        EmptyModelActionText = string.Empty;
        if (_engines.Count == 0)
        {
            EmptyModelTitle = "还没有推理引擎";
            EmptyModelHint = "先添加推理引擎，再导入与引擎格式匹配的模型。";
            EmptyModelActionText = "添加引擎";
            EmptyModelActionCommand = AddEngineCommand;
            return;
        }
        if (_selEngine is null)
        {
            EmptyModelTitle = "未选择推理引擎";
            EmptyModelHint = "先在上方选择一个推理引擎，再导入模型。";
            return;
        }
        var modelDir = CatalogModelDir;
        if (string.IsNullOrWhiteSpace(modelDir) || !Directory.Exists(modelDir))
        {
            EmptyModelTitle = "未设置模型目录";
            EmptyModelHint = "在「目录」中选择一个可用的模型目录，再导入模型。";
            EmptyModelActionText = "设置目录";
            EmptyModelActionCommand = EditDirectoriesCommand;
            return;
        }
        var format = ModelImportService.NormalizeFormat(_selEngine.ModelFormat);
        var state = ModelImportService.InspectDirectory(modelDir, format, _catalog?.ModelFormats ?? Array.Empty<string>());
        if (!state.IsEmpty && state.OtherModelFormats.Count > 0)
        {
            EmptyModelTitle = "没有匹配的模型";
            var found = string.Join("、", state.OtherModelFormats.Select(f => "." + f));
            EmptyModelHint = $"当前引擎「{_selEngine.Display}」需要 .{format} 模型；模型目录里找到的是 {found}。换一个引擎，或导入 .{format} 模型。";
        }
        else if (state.IsEmpty)
        {
            EmptyModelTitle = "模型目录为空";
            EmptyModelHint = $"把 .{format} 模型文件拖到这里，或点「导入模型」。";
        }
        else
        {
            EmptyModelTitle = "没有匹配的模型";
            EmptyModelHint = $"目录里没有 .{format} 模型；把 .{format} 模型文件拖到这里，或点「导入模型」。";
        }
        EmptyModelActionText = $"导入 .{format} 模型";
        EmptyModelActionCommand = ImportModelCommand;
    }

    private bool _isImporting;
    public bool IsImporting
    {
        get => _isImporting;
        private set
        {
            if (SetProperty(ref _isImporting, value)) Raise(nameof(CanImportModel));
        }
    }

    private double _importProgressPercent;
    public double ImportProgressPercent
    {
        get => _importProgressPercent;
        private set => SetProperty(ref _importProgressPercent, value);
    }

    private string _importProgressText = string.Empty;
    public string ImportProgressText
    {
        get => _importProgressText;
        private set => SetProperty(ref _importProgressText, value);
    }

    private CancellationTokenSource? _importCts;

    private string _modelCountText = "0 个匹配";
    public string ModelCountText
    {
        get => _modelCountText;
        private set => SetProperty(ref _modelCountText, value);
    }

    private string _paramTierMetaText = "—";
    public string ParamTierMetaText
    {
        get => _paramTierMetaText;
        private set => SetProperty(ref _paramTierMetaText, value);
    }

    private string _summaryPresetText = "—";
    public string SummaryPresetText
    {
        get => _summaryPresetText;
        private set => SetProperty(ref _summaryPresetText, value);
    }

    public ObservableCollection<SummaryIssue> SummaryIssues { get; } = new();
    public bool HasSummaryIssues => SummaryIssues.Count > 0;
    public string SummaryIssueBadgeText => $"{SummaryIssues.Count} 项提示";

    private string _summaryStatusTitle = "选择引擎与模型";
    public string SummaryStatusTitle
    {
        get => _summaryStatusTitle;
        private set => SetProperty(ref _summaryStatusTitle, value);
    }

    private string _summaryStatusDetail = "";
    public string SummaryStatusDetail
    {
        get => _summaryStatusDetail;
        private set => SetProperty(ref _summaryStatusDetail, value);
    }

    private bool _summaryStatusOk;
    public bool SummaryStatusOk
    {
        get => _summaryStatusOk;
        private set => SetProperty(ref _summaryStatusOk, value);
    }

    private bool _summaryStatusAttention = true;
    public bool SummaryStatusAttention
    {
        get => _summaryStatusAttention;
        private set => SetProperty(ref _summaryStatusAttention, value);
    }

    private bool _isSummaryDetailsOpen;
    public bool IsSummaryDetailsOpen
    {
        get => _isSummaryDetailsOpen;
        set => SetProperty(ref _isSummaryDetailsOpen, value);
    }

    private string _recentUnavailableText = string.Empty;
    public string RecentUnavailableText
    {
        get => _recentUnavailableText;
        private set
        {
            if (SetProperty(ref _recentUnavailableText, value)) Raise(nameof(HasUnavailableRecents));
        }
    }

    public bool HasUnavailableRecents => RecentUnavailableText.Length > 0;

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

    private string _paramDiagnosticText = string.Empty;
    public string ParamDiagnosticText
    {
        get => _paramDiagnosticText;
        private set
        {
            if (SetProperty(ref _paramDiagnosticText, value)) Raise(nameof(HasParamDiagnostics));
        }
    }

    public bool HasParamDiagnostics => ParamDiagnosticText.Length > 0;

    private bool _showVramAlert;
    public bool ShowVramAlert
    {
        get => _showVramAlert;
        private set => SetProperty(ref _showVramAlert, value);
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

    /// <summary>软件审计只收关键操作；调用方不得传入提示词、模型输出、密钥或环境变量值。</summary>
    private void Audit(string eventName, string message, string level = "Info", long? runId = null)
    {
        try { _softwareLog.Write(level, eventName, message, runId); }
        catch { }
    }

    /// <summary>自定义日志目录可能在 AppRoot 之外：此时显示绝对路径而不是误导性的 ../。</summary>
    private string DisplayLogPath(string path)
    {
        var relative = Path.GetRelativePath(_cfg.AppRoot, path);
        return relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? path
            : relative;
    }

    private void UpdateLogPathText()
    {
        if (_loggingConfig.Engine.Enabled && !_logFileEnded && _logFile.IsOpen && !string.IsNullOrEmpty(_logFile.Path))
            LogPathText = "日志写入 " + DisplayLogPath(_logFile.Path);
        else if (!_loggingConfig.Engine.Enabled)
            LogPathText = "引擎日志已关闭";
        else if (_launch.IsRunning || IsStarting)
            LogPathText = "引擎日志正在准备";
        else
            LogPathText = "引擎日志将在下次启动创建";
    }

    private void OnEngineLogHealthChanged(LogFileHealth health)
    {
        if (!health.Degraded || !_engineLogDegraded)
        {
            _engineLogDegraded = health.Degraded;
            if (health.Degraded)
            {
                Audit("log.engine_degraded", health.LastError ?? "引擎日志写入降级", "Warn");
                UiPost(() =>
                {
                    SetStatus("引擎日志写入异常，实时日志仍可用", true);
                    Announce("引擎日志写入异常", health.LastError ?? "请检查磁盘空间与 logs 目录权限。", NotificationType.Error);
                });
            }
        }
    }

    private void OnSoftwareLogHealthChanged(LogFileHealth health)
    {
        if (!health.Degraded || !_softwareLogDegraded)
        {
            _softwareLogDegraded = health.Degraded;
            if (health.Degraded)
                UiPost(() =>
                {
                    SetStatus("软件日志写入异常，设置与启动不受影响", true);
                    Announce("软件日志写入异常", health.LastError ?? "请检查磁盘空间与 logs 目录权限。", NotificationType.Error);
                });
        }
    }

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
        RefreshFavoriteCommands();
        Raise(nameof(CanStart));
        Raise(nameof(CanStop));
        Raise(nameof(CanSelectConfiguration));
        Raise(nameof(CanEditParam));
        Raise(nameof(CanImportModel));
        Raise(nameof(CanOpenBench));
        Raise(nameof(CanOpenWeb));
        Raise(nameof(StartHint));
        TrayCommandStateChanged?.Invoke(CanStart, CanStop);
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
        _logFeed.MarkPending();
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
                // 首启一次性把旧同名 .txt 导入 config.json 的「参数档」，再重扫一次让档位进入快照。
                var import = _paramImport.EnsureImported(snapshot.Config, catalog);
                if (import is { Changed: true })
                {
                    snapshot = _cfg.LoadSnapshot();
                    catalog = _catalogService.Scan(snapshot.Config, gen, snapshot.Diagnostics, token);
                }
                return (snapshot, catalog);
            }, token).ConfigureAwait(true);

            if (_closing || gen != _scanGeneration) return;
            var apply = _cfg.ApplySnapshot(result.snapshot);
            if (!apply.Applied)
            {
                SetStatus(apply.Diagnostic?.Message ?? "配置不可用", true);
                return;
            }
            _cfg.ExportSnapshot(); // 从唯一 config.json 刷新只读导出快照；失败不影响主流程
            var latestLogging = _cfg.GetLoggingSettings();
            if (!SameLoggingConfig(_loggingConfig, latestLogging))
                ApplyLoggingSettings(latestLogging);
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
        _engines = new List<Engine>();
        var seenEngines = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var engine in snapshot.Engines)
            if (seenEngines.Add(engine.Name)) _engines.Add(engine);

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
        // EngineChoices 清空重建会让 Arc Select 把 SelectedIndex 复位为 -1；即使选中名未变，也要重新通知索引。
        Raise(nameof(SelectedEngineIndex));

        // 引擎级诊断（缺 exe、格式不认识）必须计入警告：否则 0 引擎时「配置诊断」静默无内容。
        _warnLines = snapshot.Diagnostics
            .Select(d => d.Message)
            .ToArray();
        _warnCount = _warnLines.Length;
        _warnText = string.Join("\n", _warnLines);
        if (snapshot.Diagnostics.Count != _lastConfigDiagnosticCount)
        {
            Audit("config.diagnostics", $"count={snapshot.Diagnostics.Count}; warnings={_warnCount}",
                snapshot.Diagnostics.Count > 0 ? "Warn" : "Info");
            _lastConfigDiagnosticCount = snapshot.Diagnostics.Count;
        }
        Raise(nameof(ConfigWarningsText));
        Raise(nameof(WarningCount));
        Raise(nameof(ConfigWarningsToolTip));
        SetStatus(_engines.Count == 0
            ? $"未加载到引擎 · 配置目录 {_cfg.StateRoot}"
            : _warnCount > 0 ? $"配置已加载（{_warnCount} 项警告）" : "配置已加载",
            _engines.Count == 0);
        // 配置加载完就刷新「最近」：引擎显示名来自本次快照，启动时再补一次。
        RefreshRecents();
        UpdateRunState();
        RefreshFavorites();
        RefreshEmptyModelHint();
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
        ModelCountText = "0 个匹配";
        Presets.Clear();
        ApplyModelIndex(-1);

        if (_selEngine is not null)
        {
            var seenModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var model in _catalog?.ModelsFor(_selEngine.Name) ?? Array.Empty<Model>())
            {
                var key = ConfigService.ModelKey(CatalogModelDir, model.Path);
                if (!seenModels.Add(key)) continue;
                _models.Add(model);
                Cards.Add(BuildCard(model));
            }
            HasModels = _models.Count > 0;
            ModelCountText = $"{_models.Count} 个匹配";
        }
        SyncCardSelection();

        FillPresets();
        ReloadParam(); // INV 1a：换引擎后参数卡清空/重读
        Raise(nameof(CanEditParam));
        UpdateMetrics();
        UpdateRunState();
        RefreshEmptyModelHint();
        SetStatus(_models.Count == 0 ? "该引擎下没有可用模型" : $"引擎: {CurrentEngineDisplay}");

        _ui.Engine = _selEngine?.Name ?? string.Empty;
        if (_selEngine is not null) _ui.Save(_cfg.StateRoot);
    }

    private void OnModelChanged(int index)
    {
        _selModel = index >= 0 && index < _models.Count ? _models[index] : null;
        _syncingModelKey = true;
        SelectedModelKey = _selModel is null ? string.Empty : ConfigService.ModelKey(CatalogModelDir, _selModel.Path);
        _syncingModelKey = false;
        FillPresets();
        ReloadParam(); // INV 1a：选模型即重读参数，保证「预览 = 执行」
        SyncCardSelection();
        Raise(nameof(CanEditParam));
        UpdateRunState();
        RefreshEmptyModelHint();

        if (_selModel is not null && _selEngine is not null)
        {
            _ui.Engine = _selEngine.Name;
            _ui.Model = ConfigService.ModelKey(CatalogModelDir, _selModel.Path);
            _ui.Save(_cfg.StateRoot);
        }
    }

    private void FillPresets()
    {
        _presetFilling = true;
        Presets.Clear();
        Presets.Add(new PresetChoice("默认", string.Empty));
        if (_selModel is not null)
        {
            foreach (var tier in _selModel.Presets.OrderBy(t => t.Tag, StringComparer.OrdinalIgnoreCase))
            {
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
                if (string.Equals(Presets[i].Tag, want, StringComparison.OrdinalIgnoreCase))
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

    /// <summary>当前选中参数档的 tag："" = 默认档，null = 无档（用引擎默认参数）。</summary>
    private string? CurrentParamTag()
    {
        if (_selModel is null) return null;
        var tag = SelectedPresetIndex > 0 && SelectedPresetIndex < Presets.Count
            ? Presets[SelectedPresetIndex].Tag
            : string.Empty;
        return tag.Length > 0 || _selModel.HasParamFile ? tag : null;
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
    // IR-10：读参数、读环境变量、出计划合成一次 Core 调用——计划用的是本次读到的环境变量。
    private void ReloadParam()
    {
        if (IsParamEditorOpen) CancelParamDraft(); // 选引擎/模型/切档后草稿失效，避免展示与执行不一致
        var read = ParamSelectionReader.Read(_ps, _cfg, _selEngine, _selModel, CurrentParamTag(),
            CatalogModelDir, CatalogTemplateDir, _catalog?.ModelFormats ?? Array.Empty<string>(),
            CurrentParamTier());
        _selParam = read.Param;
        _selectedEnv = read.Environment;
        _paramDiagnostics = read.Diagnostics;
        ParamDiagnosticText = string.Join(Environment.NewLine, read.Diagnostics.Select(d => d.Message));
        LaunchCommandText = read.Plan?.LogCommand ?? string.Empty;
        UpdateSelectionSummary(read.Plan);
        RebuildSummaryIssues();
        RefreshFavoriteCommands();
        RefreshRecents();
    }

    private void UpdateSelectionSummary(LaunchPlan? plan)
    {
        HasSelectedModel = _selModel is not null;
        SelectedModelTitle = _selModel is null
            ? "未选择模型"
            : Path.GetFileNameWithoutExtension(_selModel.Path);
        SelectedModelFile = _selModel?.Path ?? "—";
        var selectedCard = Cards.FirstOrDefault(c => c.Key == SelectedModelKey);
        SelectedModelSubtitle = _selModel is null
            ? "选择引擎后再选择模型"
            : string.IsNullOrEmpty(selectedCard?.Meta) ? "模型位于配置的模型目录根" : selectedCard.Meta;
        SelectedModelContext = CurrentContextText();
        EndpointValue = plan?.Endpoint is { } ep ? ep.Display : "—";
        ParamSourceText = _selEngine?.ModelIsConfigFile == true
            ? "模型配置"
            : _selParam?.HasFile == true
                ? string.IsNullOrEmpty(_selParam.ProfileSource) ? Path.GetFileName(_selParam.SourceFile) : _selParam.ProfileSource
                : "引擎默认参数";
        var modelSize = _selModel is null || _selModel.SizeBytes < 0 ? Dash : FormatSize(_selModel.SizeBytes);
        ParamTierMetaText = _selModel is null ? Dash : $"{modelSize} · {Presets.Count} 个档位可选";
        SummaryPresetText = _selModel is null ? Dash : $"{CurrentParamTier()} · {modelSize}";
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
            ? "配置内参数"
            : $"{totalTiers} 个参数档";
        var dir = CatalogModelDir;
        var rel = m.Path.StartsWith(dir, StringComparison.OrdinalIgnoreCase)
            ? m.Path[dir.Length..].TrimStart('\\', '/')
            : string.Empty;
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
        var metaParts = new List<string>();
        if (format.Length > 1) metaParts.Add(format);
        if (quant.Length > 0) metaParts.Add(quant);
        metaParts.Add(size);
        metaParts.Add(tier);
        var meta = string.Join(" · ", metaParts);
        return new ModelCard(ConfigService.ModelKey(CatalogModelDir, m.Path), title, meta,
            $"{title}\n{rel}\n{meta}", OnCardSelected);
    }

    private void OnCardSelected(ModelCard card)
    {
        SelectedModelKey = card.Key;
        // 草稿未保存时 setters 会挂起切换并弹确认；先把卡片高亮退回当前真实选择，确认后再同步。
        if (!string.Equals(SelectedModelKey, card.Key, StringComparison.OrdinalIgnoreCase))
            SyncCardSelection();
    }

    private void SyncCardSelection()
    {
        foreach (var card in Cards)
            card.SetSelectedQuiet(string.Equals(card.Key, SelectedModelKey, StringComparison.OrdinalIgnoreCase));
    }

    private void RebuildSummaryIssues()
    {
        SummaryIssues.Clear();
        if (_vramShortage && _vramShortageDetail.Length > 0)
            SummaryIssues.Add(new SummaryIssue("显存可能不足", _vramShortageDetail, "调整参数档", FocusParamCommand));
        foreach (var diagnostic in _paramDiagnostics)
        {
            string title, detail, action;
            if (diagnostic.Path is { Length: > 0 } && diagnostic.Message.StartsWith("路径无法解析", StringComparison.Ordinal))
            {
                title = "路径无法解析";
                detail = $"{Path.GetFileName(diagnostic.Path)} 未找到；将保持原样，启动可能失败。";
                action = "查看完整路径";
            }
            else if (diagnostic.Message.StartsWith("参数档已按当前引擎规范化", StringComparison.Ordinal))
            {
                title = "参数已规范化";
                detail = diagnostic.Message;
                action = "查看启动命令";
            }
            else if (diagnostic.Message.StartsWith("参数文件读取失败", StringComparison.Ordinal))
            {
                title = "参数文件读取失败";
                detail = diagnostic.Message;
                action = "查看详情";
            }
            else
            {
                title = "参数提示";
                detail = diagnostic.Message;
                action = "查看详情";
            }
            SummaryIssues.Add(new SummaryIssue(title, detail, action, ShowSummaryDetailsCommand));
        }
        Raise(nameof(HasSummaryIssues));
        Raise(nameof(SummaryIssueBadgeText));
        RefreshSummaryStatus();
    }

    private void RefreshSummaryStatus()
    {
        var count = SummaryIssues.Count;
        string title, detail;
        bool ok, attention;
        if (IsRunning || IsStarting)
        {
            title = IsStarting ? "服务正在启动" : "服务运行中";
            detail = "当前选择已锁定，停止后可修改。";
            ok = !IsStarting;
            attention = IsStarting;
        }
        else if (_selEngine is null)
        {
            title = "还不能启动";
            detail = _engines.Count == 0 ? "先添加引擎或设置引擎目录。" : "先选择一个推理引擎。";
            ok = false;
            attention = true;
        }
        else if (_selModel is null)
        {
            title = "还不能启动";
            detail = _models.Count == 0
                ? "该引擎下没有可用模型，请放入匹配格式的模型或点「导入模型」。"
                : "先选择一个模型。";
            ok = false;
            attention = true;
        }
        else if (count > 0)
        {
            title = $"可以启动，有 {count} 项提示";
            detail = "建议先确认下面的提示。";
            ok = false;
            attention = true;
        }
        else
        {
            title = "可以启动";
            detail = "当前选择已就绪。";
            ok = true;
            attention = false;
        }
        SummaryStatusTitle = title;
        SummaryStatusDetail = detail;
        SummaryStatusOk = ok;
        SummaryStatusAttention = attention;
    }

    // ---------- 启动 / 停止 ----------

    private async Task StartAsync()
    {
        if (_launch.IsRunning || _stopping || _selEngine is null || _selModel is null) return;
        if (Owner is not Visual owner) return;

        ReloadParam(); // INV 1b：启动前第二次重读（参数文件在外部改过也要生效）
        var plan = BuildCurrentPlan();
        if (plan is null) return;
        Audit("engine.launch_requested",
            $"engine={plan.EngineDisplay}; model={plan.ModelDisplay}; preset={plan.ParameterTier}; endpoint={plan.Endpoint?.Display ?? "—"}");

        if (plan.Endpoint is { } endpoint && !LaunchProbe.IsPortFree(endpoint.BindHost, endpoint.Port))
        {
            var alt = LaunchProbe.FindFreePort(endpoint.BindHost, endpoint.Port);
            var occupier = LaunchProbe.OccupierOf(endpoint.Port);
            var who = string.IsNullOrEmpty(occupier) ? "未知进程" : occupier;
            Audit("engine.port_conflict", $"endpoint={endpoint.Display}; occupier={who}; alternative={alt?.ToString() ?? "—"}", "Warn");
            var msg = $"端口 {endpoint.Display} 已被 {who} 占用。" +
                      (alt is null ? string.Empty : $"\n建议使用替代端口 {alt}。");
            _ = owner;
            var useAlt = await _dialogs.ConfirmAsync("端口被占用", msg, "使用替代端口", "仍用原端口");
            if (useAlt && alt is int port) plan = BuildCurrentPlan(port) ?? plan;
        }

        HasRunSession = true;
        MainViewMode = "run";
        ClearLog();
        UpdateLogPathText();

        long runId;
        string error;
        try { runId = _launch.Start(plan, out error); }
        catch (Exception ex)
        {
            Audit("engine.launch_exception", ex.Message, "Error", _launch.CurrentRunId);
            EndEngineLog(_launch.CurrentRunId, "start-exception", null);
            SetStatus("启动异常: " + ex.Message, true);
            RequestTray(TrayState.Error);
            await ShowFailureDialogAsync("启动失败", ex.Message, "启动引擎时发生异常。", plan, null);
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
            Audit("engine.started", $"engine={plan.EngineDisplay}; model={plan.ModelDisplay}; preset={plan.ParameterTier}", "Info", runId);
            UpdateRunState();
            SetStatus("运行中");
            RequestTray(TrayState.Running);
            Announce("已启动", $"「{_selModel.Display}」正在加载…");
            StartProbe(runId);
        }
        else
        {
            EndEngineLog(_launch.CurrentRunId, "start-failed", null);
            Audit("engine.launch_failed", error, "Error", _launch.CurrentRunId);
            SetStatus("启动失败: " + error, true);
            RequestTray(TrayState.Error);
            await ShowFailureDialogAsync("启动失败", error, "请检查引擎路径与参数。", plan, null);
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
        Audit("engine.stop_requested", $"runId={_launch.CurrentRunId}", "Info", _launch.CurrentRunId);
        RefreshCanExecute();
        try
        {
            var result = await _launch.StopAsync();
            if (!result.Success)
            {
                Audit("engine.stop_failed", result.Error ?? "进程仍在运行", "Error", _launch.CurrentRunId);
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
                _clientConnection?.UpdateKnownModel(runId, result.ModelId);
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

    private void OnCopyFeedbackTick(object? sender, EventArgs e)
    {
        _copyFeedbackTimer.Stop();
        CopyCommandText = "复制启动命令";
    }

    private async Task CopyCommandLineAsync()
    {
        if (_selEngine is null || _selModel is null) return;
        ReloadParam(); // 与启动同源
        var plan = BuildCurrentPlan();
        if (plan is null) return;
        try
        {
            var top = Owner is null ? null : TopLevel.GetTopLevel(Owner);
            var clipboard = top?.Clipboard;
            if (clipboard is null) throw new InvalidOperationException("剪贴板不可用");
            await clipboard.SetTextAsync(plan.DisplayCommand);
            CopyCommandText = "已复制 ✓";
            SetStatus("已复制启动命令");
            _copyFeedbackTimer.Stop();
            _copyFeedbackTimer.Start();
        }
        catch (Exception)
        {
            CopyCommandText = "复制启动命令";
            SetStatus("复制失败：剪贴板不可用", true);
            Announce("复制失败", "剪贴板暂不可用，请重试。", NotificationType.Error);
        }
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
        // 标题栏给引擎 · 模型；命令头只讲当前态 —— 药丸给状态，这里给运行时长或不能启动的原因。
        CommandMeta = IsRunning ? "运行时长 " + FormatUptime(_launch.Uptime)
            : IsStarting || CanStart ? string.Empty
            : StartHint;

        // 运行中显示启动那刻的快照；未运行显示当前选择（INV 3）。
        BottomEngine = _runSnapshot is not null && IsRunning ? _runSnapshot.Engine : CurrentEngineDisplay;
        BottomModel = _runSnapshot is not null && IsRunning
            ? _runSnapshot.Model
            : (_selModel is null ? Dash : Path.GetFileNameWithoutExtension(_selModel.Path));
        BottomPreset = _runSnapshot is not null && IsRunning
            ? _runSnapshot.Preset
            : CurrentParamTier();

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
        var sessionPlan = active?.Plan;
        SessionModelTitle = sessionPlan is not null
            ? Path.GetFileNameWithoutExtension(sessionPlan.ModelPath)
            : _runSnapshot is not null ? Path.GetFileNameWithoutExtension(_runSnapshot.Model)
            : _selModel is null ? Dash : Path.GetFileNameWithoutExtension(_selModel.Path);
        var sessionTier = sessionPlan?.ParameterTier;
        if (string.IsNullOrEmpty(sessionTier)) sessionTier = _runSnapshot?.Preset;
        if (string.IsNullOrEmpty(sessionTier)) sessionTier = CurrentParamTier();
        SessionModelSubtitle = sessionPlan is not null || _runSnapshot is not null
            ? $"{sessionPlan?.EngineDisplay ?? _runSnapshot?.Engine ?? CurrentEngineDisplay} · 参数档 {(string.IsNullOrEmpty(sessionTier) ? "默认" : sessionTier)}"
            : "尚未启动会话";
        if (!string.IsNullOrEmpty(_logFile.Path))
            LogPathText = "日志写入 " + DisplayLogPath(_logFile.Path);
        RefreshCanExecute();
        RefreshLogEmptyText();
    }

    private void UpdateVramSummary((double FreeMib, double NeedMib)? budget)
    {
        if (budget is not { } value)
        {
            VramToolTip = "还没有读到显存余量：本机没报 GPU 预算，或模型大小未知。";
            ShowVramAlert = false;
            _vramShortage = false;
            _vramShortageDetail = string.Empty;
            RebuildSummaryIssues();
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
            _vramShortage = false;
            _vramShortageDetail = string.Empty;
            RebuildSummaryIssues();
            return;
        }

        _vramShortage = true;
        _vramShortageDetail = $"模型权重约 {needGb:0.00} GB，可用显存少 {needGb - freeGb:0.0} GB。";
        VramToolTip = _vramShortageDetail;
        RebuildSummaryIssues();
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
        MetricsOpacity = tpsOk || pfOk || draftOk ? 1.0 : 0.55;
        if (running) CommandMeta = "运行时长 " + FormatUptime(_launch.Uptime);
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
        }
    }

    // ---------- 日志 ----------

    private void BeginEngineLogLocked(long runId)
    {
        if (!_loggingConfig.Engine.Enabled || _disposed) return;
        var run = _launch.CurrentRun;
        if (run is null || run.RunId != runId || run.Plan is not { } plan) return;
        try
        {
            _logFile.Begin(_cfg.StateRoot, new EngineLogMetadata
            {
                RunId = runId,
                Engine = plan.EngineDisplay,
                Model = plan.ModelDisplay,
                Preset = plan.ParameterTier,
            }, _loggingConfig.Engine, _loggingConfig.Folder);
        }
        catch (Exception ex)
        {
            Audit("log.engine_open_failed", ex.Message, "Error", runId);
        }
    }

    private void EndEngineLog(long runId, string endState, int? exitCode)
    {
        lock (_logFileGate)
        {
            if (_logFileRunId != runId || _logFileEnded) return;
            try { _logFile.EndRun(endState, exitCode); }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                Audit("log.engine_end_failed", ex.Message, "Error", runId);
            }
            _logFileEnded = true;
        }
    }

    private void OnOutputLineAdded(EngineLogEntry entry)
    {
        lock (_logFileGate)
        {
            if (_logFileRunId == entry.RunId) _logFile.Write(entry);
        }
        if (_closing || _disposed) return;
        _logFeed.MarkPending();
    }

    private void OnOutputSessionChanged(long runId)
    {
        lock (_logFileGate)
        {
            _logFileRunId = runId;
            _logFileEnded = false;
            BeginEngineLogLocked(runId);
        }

        var run = _launch.CurrentRun;
        if (run is { RunId: > 0 } && run.RunId == runId && run.Plan is { } plan)
        {
            var envKeys = string.Join(",", plan.Environment.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase));
            Audit("engine.session",
                $"engine={plan.EngineDisplay}; model={plan.ModelDisplay}; preset={plan.ParameterTier}; " +
                $"envKeys=[{envKeys}]; args={plan.LogArgumentNames}", "Info", runId);
        }
        UiPost(() =>
        {
            if (_launch.CurrentRunId != runId) return;
            UpdateLogPathText();
            ResetLogView();
        });
    }

    private void OnEngineExited(long runId, int code, bool userRequested)
    {
        var failed = !userRequested && code != 0;  // 主动 taskkill 也会得到 code 1
        var failedPlan = _launch.CurrentRun?.Plan;
        EndEngineLog(runId, failed ? "failed" : "stopped", code);
        Audit("engine.exited", $"exitCode={code}; userRequested={userRequested}; failed={failed}",
            failed ? "Error" : "Info", runId);
        UiPost(() =>
        {
            if (_launch.CurrentRunId != runId) return; // INV 2
            SetStatus(failed ? $"引擎异常退出 (code {code})" : "已停止", failed);
            UpdateRunState();
            UpdateLogPathText();
            if (failed)
            {
                RequestTray(TrayState.Error);
                Announce("引擎异常退出", $"退出代码 {code}，详见日志目录", NotificationType.Error);
                _ = ShowFailureDialogAsync("引擎异常退出", $"引擎意外退出，退出代码 {code}。",
                    "可复制错误、打开日志目录或导出脱敏诊断包。", failedPlan, code);
            }
            else
            {
                RequestTray(TrayState.Idle);
                Announce("引擎已退出", $"退出代码 {code}");
            }
        });
    }

    private void OnRunChanged(ActiveRun run)
    {
        if (run.State is RunState.Stopped or RunState.Failed)
            EndEngineLog(run.RunId, run.State == RunState.Failed ? "failed" : "stopped", run.ExitCode);
        UiPost(() =>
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
            // 电耗在会话期间持续积分：会话一开就让监控 VM 起表，用户没打开监控页也要有读数。
            if (run.State is RunState.Starting or RunState.Running) EnsureMonitorVm();
            else StopProbe();
            UpdateRunState();
            UpdateLogPathText();
        });
    }

    private void OnLogTimerTick(object? sender, EventArgs e)
    {
        // INV 4：dirty flag + 80ms 批量刷新 + 2000 行上限每次裁 200 行（簿记在 Core LogFeed）。
        if (!_logFeed.ConsumePending()) return;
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
        // IR-10：游标/过滤/裁剪/计数都委托 Core.LogFeed；这里只做 ObservableCollection 映射。
        var batch = _logFeed.Append(_launch.Output.EntriesAfter(snapshot.RunId, _logFeed.Cursor));
        foreach (var entry in batch.Added)
            LogLines.Add(new LogLineVm(entry.Text, SemanticBrushes.Log(entry.Level), entry.Level));
        for (var i = 0; i < batch.Trimmed && LogLines.Count > 0; i++) LogLines.RemoveAt(0);
        if (batch.Added.Count == 0) return;
        UpdateLogSummary();
        ScrollRequested?.Invoke();
    }

    private void RebuildLogFromHistory()
    {
        LogLines.Clear();
        _logFeed.Restart();
        UpdateLogSummary();
        if (_launch.Output.Snapshot().RunId <= 0) return;
        _logFeed.MarkPending();
    }

    private void ResetLogView()
    {
        LogLines.Clear();
        _logFeed.Start(_launch.Output.Snapshot().FirstSeq);
        UpdateLogSummary();
        _logFeed.MarkPending();
    }

    private void ClearLog()
    {
        _logFeed.Clear(_launch.Output.Snapshot().LastSeq);
        LogLines.Clear();
        UpdateLogSummary();
    }

    private void UpdateLogSummary()
    {
        SessionWarningCount = _logFeed.WarningCount;
        SessionErrorCount = _logFeed.ErrorCount;
        SessionLogSummary = $"{_logFeed.WarningCount} 警告 · {_logFeed.ErrorCount} 错误";
        HasLogLines = LogLines.Count > 0;
        LogBufferText = $"缓冲 {LogLines.Count:N0} / {LogFeed.MaxVisibleLines:N0} 行";
        RefreshLogEmptyText();
    }

    private void RefreshLogEmptyText()
    {
        var active = _launch.CurrentRun;
        var state = _stopping ? RunState.Stopping : active?.State ?? RunState.Idle;
        string text;
        if (_logFeed.Filter != 0 && active is not null &&
            state is RunState.Starting or RunState.Running or RunState.Stopping)
        {
            text = "当前过滤档下没有匹配日志";
        }
        else
        {
            text = state switch
            {
                RunState.Starting => "等待引擎输出…",
                RunState.Running => "等待引擎输出…",
                RunState.Stopping => "正在停止，等待引擎退出…",
                RunState.Failed => "运行失败，当前没有可显示的日志",
                RunState.Stopped => "会话已停止，当前没有可显示的日志",
                _ => HasRunSession ? "会话已结束，当前没有可显示的日志" : "还没有运行日志",
            };
        }
        LogEmptyText = text;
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
        _ui.Save(_cfg.StateRoot);
        RefreshRecents();
    }

    private void RefreshRecents()
    {
        Recents.Clear();
        var invalid = new List<string>();
        foreach (var r in _ui.Recents)
        {
            var engine = _engines.FirstOrDefault(e => e.Name == r.Engine)?.Display ?? r.Engine;
            var model = Path.GetFileNameWithoutExtension(r.Model);
            var preset = string.IsNullOrEmpty(r.Preset) ? "默认" : r.Preset;
            var (available, reason) = ResolveRecent(r);
            var label = $"{model} · {preset}";
            var tooltip = $"引擎：{engine}\n模型：{r.Model}\n参数档：{preset}" +
                          (available ? string.Empty : $"\n不可用：{reason}");
            var isCurrent = string.Equals(_selEngine?.Name ?? string.Empty, r.Engine, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(CurrentModelKey().Replace('\\', '/'), r.Model.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(CurrentParamTier(), preset, StringComparison.OrdinalIgnoreCase);
            if (!available) invalid.Add($"{label}（{reason}）");
            Recents.Add(new RecentChoice(label, tooltip, available, isCurrent, new RelayCommand(_ => ApplyRecent(r))));
        }
        RecentUnavailableText = invalid.Count == 0 ? string.Empty : "不可用：" + string.Join("；", invalid);
        Raise(nameof(HasRecents));
    }

    private (bool Available, string Reason) ResolveRecent(UiState.Recent recent)
    {
        var preset = recent.Preset is "默认" or "引擎默认" or "配置内参数" ? string.Empty : recent.Preset;
        var resolved = FavoriteSelection.Resolve(new UiState.Favorite
        {
            Engine = recent.Engine, Model = recent.Model, Preset = preset,
        }, _catalog);
        return resolved.Available ? (true, string.Empty) : (false, resolved.UnavailableReason);
    }

    private void ApplyRecent(UiState.Recent recent)
    {
        if (HasUnsavedParamDraft)
        {
            _ = ConfirmDraftBeforeSwitchAsync(() => { ApplyRecentCore(recent); return Task.CompletedTask; });
            return;
        }
        ApplyRecentCore(recent);
    }

    private void ApplyRecentCore(UiState.Recent recent)
    {
        if (!CanSelectConfiguration)
        {
            SetStatus("请先停止服务，再切回最近组合", true);
            return;
        }
        var (available, reason) = ResolveRecent(recent);
        if (!available)
        {
            SetStatus("最近项已失效：" + reason, true);
            return;
        }
        if (!RestoreSelection(recent.Engine, recent.Model))
        {
            SetStatus("最近项已失效（引擎/模型不在当前配置中）", true);
            return;
        }
        var index = 0;
        if (recent.Preset != "默认" && recent.Preset != "配置内参数" && recent.Preset != "引擎默认")
        {
            index = -1;
            for (var i = 0; i < Presets.Count; i++)
                if (string.Equals(Presets[i].Tag, recent.Preset, StringComparison.OrdinalIgnoreCase)) { index = i; break; }
            if (index < 0)
            {
                SetStatus("最近项已失效：参数档已不存在（" + recent.Preset + "）", true);
                return;
            }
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
        ReloadParam();
        var envKeys = string.Join(",", edited.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase));
        Audit("environment.saved", $"model={_selModel.Display}; count={edited.Count}; keys=[{envKeys}]");
        SetStatus($"已保存「{_selModel.Display}」的环境变量（{edited.Count} 条）");
        if (saved.MigrationNotice is { } notice)
            await _dialogs.ShowAsync("环境变量已迁移", notice.Message,
                "旧运行覆盖中的环境变量已合拢进唯一 config.json，历史文件保留只读兼容。",
                new[] { new DialogAction("确定", "ok", ButtonVariant.Primary) });
    }

    private async Task ImportParamTxtAsync()
    {
        var snapshot = _cfg.LoadSnapshot();
        var catalog = _catalogService.Scan(snapshot.Config, ++_scanGeneration, snapshot.Diagnostics);
        var result = _paramImport.Import(snapshot.Config, catalog);
        if (!result.Changed)
        {
            var why = result.Diagnostics.FirstOrDefault()?.Message ?? "写入失败";
            SetStatus("重新导入 .txt 失败：" + why, true);
            await _dialogs.ShowAsync("导入失败", why, "旧 .txt 与现有参数档均未改动。",
                new[] { new DialogAction("确定", "ok", ButtonVariant.Danger) });
            return;
        }
        RefreshAll();
        var detail = result.Diagnostics.Count > 0
            ? "\n\n诊断：" + string.Join("\n", result.Diagnostics.Take(5).Select(d => d.Message)) : string.Empty;
        SetStatus($"已从 .txt 重新导入 {result.Models} 个模型、{result.Tiers} 个参数档");
        await _dialogs.ShowAsync("重新导入完成",
            $"已导入 {result.Models} 个模型、{result.Tiers} 个参数档到 config.json 的「参数档」。\n" +
            "原 .txt 保持只读不动。确认框与启动命令同源。",
            "导入结果" + detail, new[] { new DialogAction("确定", "ok", ButtonVariant.Primary) });
    }

    private void OpenConfigFile()
    {
        var path = _cfg.ConfigPath;
        if (!File.Exists(path))
        {
            SetStatus("配置文件不存在：" + path, true);
            _ = _dialogs.ShowAsync("配置文件不存在",
                $"未在状态目录找到 config.json：\n{path}\n\n请检查首次配置生成的诊断信息。",
                string.Empty, new[] { new DialogAction("确定", "ok", ButtonVariant.Danger) });
            return;
        }
        if (OpenFile(path, "配置文件")) SetStatus("已打开配置文件");
    }

    /// <summary>目录未设置/不存在时直接进入目录设置，不打开无效的 explorer 路径。</summary>
    private async Task OpenConfiguredDirectoryAsync(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            SetStatus("尚未设置可用的目录，请先在「目录设置」中选择");
            await EditDirectoriesAsync().ConfigureAwait(true);
            return;
        }
        OpenFolder(dir);
    }

    /// <summary>从本地选择模型文件并复制到模型目录（纯本地，不下载、不联网）。</summary>
    private async Task ImportModelAsync()
    {
        if (IsImporting)
        {
            SetStatus("正在导入模型，请先等待完成或取消");
            return;
        }
        if (IsRunning || IsStarting)
        {
            SetStatus("服务运行中不能导入模型，请先停止服务", true);
            return;
        }
        if (_selEngine is null)
        {
            SetStatus("请先选择推理引擎，再导入模型", true);
            await ShowImportErrorAsync("无法导入模型", "请先选择一个推理引擎，再导入模型。",
                "导入前需要按当前引擎的模型格式校验扩展名。").ConfigureAwait(true);
            return;
        }

        var dir = CatalogModelDir;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            SetStatus("请先设置模型目录");
            await EditDirectoriesAsync().ConfigureAwait(true);
            dir = CatalogModelDir;
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
        }

        var top = Owner is null ? null : TopLevel.GetTopLevel(Owner);
        if (top?.StorageProvider is null) return;
        var format = ModelImportService.NormalizeFormat(_selEngine.ModelFormat);
        var patterns = format.Length > 0
            ? new[] { "*." + format }
            : (_catalog?.ModelFormats ?? Array.Empty<string>()).Select(f => "*." + f).ToArray();
        if (patterns.Length == 0) patterns = new[] { "*.gguf", "*.ninfer", "*.strata", "*.cyber", "*.basalt" };
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择本地模型文件（复制到模型目录）",
            AllowMultiple = true,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(format.Length > 0 ? $"当前引擎模型（.{format}）" : "本地模型文件")
                {
                    Patterns = patterns,
                },
                new FilePickerFileType("所有文件") { Patterns = new[] { "*" } },
            },
        }).ConfigureAwait(true);
        if (files.Count == 0) return;
        var paths = files
            .Select(f => f.TryGetLocalPath())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!)
            .ToArray();
        if (paths.Length == 0) return;
        await ImportModelPathsAsync(paths).ConfigureAwait(true);
    }

    /// <summary>拖入准备页的本地文件走同一导入流程。</summary>
    public Task ImportDroppedModelsAsync(IReadOnlyList<string> paths) => ImportModelPathsAsync(paths);

    /// <summary>校验全部文件后再开始复制；复制走临时文件 + 进度 + 可取消，完成后重扫并选中新模型。</summary>
    private async Task ImportModelPathsAsync(IReadOnlyList<string> paths)
    {
        if (IsImporting)
        {
            SetStatus("正在导入模型，请先等待完成或取消");
            return;
        }
        if (IsRunning || IsStarting)
        {
            SetStatus("服务运行中不能导入模型，请先停止服务", true);
            return;
        }
        var uniquePaths = paths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (uniquePaths.Count == 0) return;

        var dir = CatalogModelDir;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            SetStatus("请先设置模型目录");
            await EditDirectoriesAsync().ConfigureAwait(true);
            dir = CatalogModelDir;
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
        }
        if (_selEngine is null)
        {
            SetStatus("请先选择推理引擎，再导入模型", true);
            await ShowImportErrorAsync("无法导入模型", "请先选择一个推理引擎，再导入模型。",
                "导入前需要按当前引擎的模型格式校验扩展名。").ConfigureAwait(true);
            return;
        }

        var engine = _selEngine;
        var free = ModelImportService.GetAvailableFreeBytes(dir);
        long reserved = 0;
        var checks = new List<ModelImportCheck>();
        var seenDest = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in uniquePaths)
        {
            var available = free.HasValue ? Math.Max(0, free.Value - reserved) : (long?)null;
            var check = ModelImportService.Validate(path, dir, engine.Display, engine.ModelFormat, available);
            if (check.Error == ModelImportError.AlreadyInModelDirectory)
            {
                checks.Add(check);
                continue;
            }
            if (!check.Ok)
            {
                SetStatus("无法导入模型：" + check.Message, true);
                await ShowImportErrorAsync("无法导入模型", check.Message,
                    "未复制任何文件。请确认引擎格式、模型目录、同名文件与磁盘空间后重试。").ConfigureAwait(true);
                return;
            }
            if (!seenDest.Add(check.DestinationPath))
            {
                var duplicate = $"同一批中有同名文件：{Path.GetFileName(check.DestinationPath)}（未导入任何文件）。";
                SetStatus(duplicate, true);
                await ShowImportErrorAsync("无法导入模型", duplicate, "请分次导入或重命名其中一个文件。").ConfigureAwait(true);
                return;
            }
            reserved += check.SizeBytes;
            checks.Add(check);
        }

        var toCopy = checks.Where(c => c.Ok).ToList();
        if (toCopy.Count == 0)
        {
            var existingName = Path.GetFileName(checks[^1].SourcePath);
            SetStatus("模型已在模型目录中，正在重新扫描");
            await RefreshAllAsync().ConfigureAwait(true);
            SelectModelFile(existingName);
            return;
        }

        _importCts?.Dispose();
        _importCts = new CancellationTokenSource();
        var token = _importCts.Token;
        IsImporting = true;
        var canceled = false;
        Exception? copyError = null;
        string? lastImportedName = null;
        try
        {
            for (var i = 0; i < toCopy.Count; i++)
            {
                var check = toCopy[i];
                var fileName = Path.GetFileName(check.DestinationPath);
                var ordinal = i + 1;
                var totalCount = toCopy.Count;
                var progress = new Progress<long>(bytes =>
                {
                    var pct = check.SizeBytes > 0 ? Math.Min(100d, bytes * 100d / check.SizeBytes) : 100d;
                    ImportProgressPercent = pct;
                    var scope = totalCount > 1 ? $"{fileName}（{ordinal}/{totalCount}）" : fileName;
                    ImportProgressText = $"正在导入 {scope} — {pct:0}% · {ModelImportService.FormatSize(bytes)} / {ModelImportService.FormatSize(check.SizeBytes)}";
                });
                ImportProgressPercent = 0;
                ImportProgressText = $"正在导入 {fileName} — 0%";
                await ModelImportService.CopyAsync(check.SourcePath, check.DestinationPath, progress, token).ConfigureAwait(true);
                lastImportedName = fileName;
                Audit("model.imported", $"{Path.GetFileName(check.SourcePath)} -> {check.DestinationPath}");
            }
        }
        catch (OperationCanceledException) { canceled = true; }
        catch (Exception ex) { copyError = ex; }
        finally
        {
            IsImporting = false;
            _importCts?.Dispose();
            _importCts = null;
            ImportProgressPercent = 0;
            ImportProgressText = string.Empty;
        }

        if (copyError is not null)
        {
            SetStatus("导入模型失败：" + copyError.Message, true);
            await ShowImportErrorAsync("导入模型失败", copyError.Message,
                "请确认磁盘空间与目标目录写入权限；未完成的临时文件已清理。").ConfigureAwait(true);
            return;
        }
        if (lastImportedName is null)
        {
            if (canceled) SetStatus("已取消导入");
            return;
        }

        await RefreshAllAsync().ConfigureAwait(true);
        SelectModelFile(lastImportedName);
        SetStatus(canceled ? $"已取消导入（已完成 {lastImportedName}）" : $"已导入并选择模型 {lastImportedName}");
    }

    private void SelectModelFile(string fileName)
    {
        for (var i = 0; i < _models.Count; i++)
        {
            if (!string.Equals(Path.GetFileName(_models[i].Path), fileName, StringComparison.OrdinalIgnoreCase)) continue;
            SelectedModelIndex = i;
            return;
        }
    }

    private async Task ShowImportErrorAsync(string title, string message, string hint)
    {
        await _dialogs.ShowAsync(title, message, hint,
            new[] { new DialogAction("确定", "ok", ButtonVariant.Danger) }).ConfigureAwait(true);
    }

    /// <summary>目录设置：改动写唯一载体 config.json；应用后重新扫描一次让三页一起换目录。</summary>
    private async Task EditDirectoriesAsync()
    {
        if (IsRunning || IsStarting)
        {
            SetStatus("服务运行中不能改目录，请先停止服务", true);
            return;
        }

        var applied = _cfg.GetDirectoryOverrides();
        var result = await _dialogs.EditDirectoriesAsync(new DirectoryEditRequest(
            CatalogEngineDir, CatalogModelDir, CatalogTemplateDir,
            applied.EngineDir is not null, applied.ModelDir is not null));
        if (result is null) return;

        if (result.ResetOverrides)
        {
            if (!_cfg.ClearLegacyDirectoryOverride(out var resetError))
            {
                SetStatus("恢复配置值失败：" + resetError, true);
                _ = _dialogs.ShowAsync("恢复失败", resetError ?? "未知原因", "旧运行覆盖写入失败。",
                    new[] { new DialogAction("确定", "ok", ButtonVariant.Danger) });
                return;
            }

            Audit("directory.settings_reset", "legacy directory override cleared");
            SetStatus("已恢复 config.json 的目录，正在重新扫描");
            RefreshAll();
            return;
        }

        var next = new DirectoryOverrides
        {
            EngineDir = result.EngineDir,
            ModelDir = result.ModelDir,
        };
        if (!_cfg.SaveDirectoryOverrides(next, out var error) ||
            !_cfg.SaveTemplateDir(result.TemplateDir, out error))
        {
            SetStatus("目录保存失败：" + error, true);
            _ = _dialogs.ShowAsync("保存失败", error ?? "未知原因", "config.json 写入失败。",
                new[] { new DialogAction("确定", "ok", ButtonVariant.Danger) });
            return;
        }

        Audit("directory.settings_saved", result.ResetOverrides ? "directory overrides reset" : "directory overrides updated");
        SetStatus("目录已更新，正在重新扫描");
        RefreshAll();
    }

    /// <summary>添加引擎：UI 手动指定 exe/转发壳并跑探针，保存进唯一 config.json 后重新扫描。</summary>
    private async Task AddEngineAsync()
    {
        if (IsRunning || IsStarting)
        {
            SetStatus("服务运行中不能添加引擎，请先停止服务", true);
            return;
        }

        var result = await _dialogs.EditEngineAsync(_cfg.Current.Engines).ConfigureAwait(true);
        if (result is null) return;
        if (!_cfg.SaveEngine(result.Key, result.Engine, out var error))
        {
            SetStatus("引擎保存失败：" + error, true);
            _ = _dialogs.ShowAsync("保存失败", error ?? "未知原因", "config.json 写入失败。",
                new[] { new DialogAction("确定", "ok", ButtonVariant.Danger) });
            return;
        }

        Audit("engine.added", $"{result.Key} ({result.Engine.ExePath})");
        SetStatus($"已添加引擎「{result.Engine.Display}」，正在重新扫描");
        RefreshAll();
    }

    /// <summary>编辑当前选中的引擎：沿用原配置键覆盖保存，模型文件不动。</summary>
    private async Task EditCurrentEngineAsync()
    {
        if (IsRunning || IsStarting)
        {
            SetStatus("服务运行中不能编辑引擎，请先停止服务", true);
            return;
        }
        if (_selEngine is null) { SetStatus("请先选择一个引擎", true); return; }
        var key = _selEngine.Name;
        if (!_cfg.Current.Engines.TryGetValue(key, out var current)) { SetStatus("找不到当前引擎的配置条目", true); return; }
        var result = await _dialogs.EditEngineAsync(_cfg.Current.Engines, key, current).ConfigureAwait(true);
        if (result is null) return;
        if (!_cfg.SaveEngine(result.Key, result.Engine, out var error))
        {
            SetStatus("引擎保存失败：" + error, true);
            _ = _dialogs.ShowAsync("保存失败", error ?? "未知原因", "config.json 写入失败。",
                new[] { new DialogAction("确定", "ok", ButtonVariant.Danger) });
            return;
        }
        Audit("engine.edited", $"{result.Key} ({result.Engine.ExePath})");
        SetStatus($"已更新引擎「{result.Engine.Display}」，正在重新扫描");
        RefreshAll();
    }

    /// <summary>删除当前选中的引擎条目；模型文件不删除。</summary>
    private async Task DeleteCurrentEngineAsync()
    {
        if (IsRunning || IsStarting)
        {
            SetStatus("服务运行中不能删除引擎，请先停止服务", true);
            return;
        }
        if (_selEngine is null) { SetStatus("请先选择一个引擎", true); return; }
        var key = _selEngine.Name;
        var display = _selEngine.Display;
        var ok = await _dialogs.ConfirmAsync("删除引擎",
            $"确定从 config.json 删除引擎「{display}」（{key}）？模型文件与参数档不会被删除。",
            "删除", "取消", isDanger: true).ConfigureAwait(true);
        if (!ok) return;
        if (!_cfg.DeleteEngine(key, out var error))
        {
            SetStatus("删除引擎失败：" + error, true);
            return;
        }
        Audit("engine.deleted", key);
        SetStatus($"已删除引擎「{display}」，正在重新扫描");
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
        _ui.Save(_cfg.StateRoot);
        Audit("electricity.settings_saved", $"pricePerKwh={result.PricePerKwh:0.####}; currency={result.Currency}");
        SetStatus(result.PricePerKwh > 0
            ? "电费单价已设为每度 " + result.PricePerKwh.ToString("0.####")
            : "电费已关闭（单价为 0）");
    }

    /// <summary>日志设置：三类独立开关，默认全关；写入唯一 config.json，当前进程立即生效。</summary>
    private async Task EditLoggingSettingsAsync()
    {
        var current = _cfg.GetLoggingSettings();
        var edited = await _dialogs.EditLoggingSettingsAsync(current, _cfg.StateRoot);
        if (edited is null) return;

        var next = edited.Clone();
        next.Normalize();
        if (!_cfg.SaveLoggingSettings(next, out var error))
        {
            var why = error ?? "未知原因";
            Audit("logging.settings_failed", why, "Warn");
            SetStatus("日志设置保存失败：" + why, true);
                await _dialogs.ShowAsync("保存失败", why, "config.json 写入失败。",
                new[] { new DialogAction("确定", "ok", ButtonVariant.Danger) });
            return;
        }

        ApplyLoggingSettings(next);
        if (_loggingConfig.Software.Enabled)
            Audit("logging.settings_applied", "软件日志已按新设置启用；当前/后续引擎运行使用新设置");
        SetStatus("日志设置已保存并立即生效");
    }

    private void ApplyLoggingSettings(LoggingConfig next)
    {
        Audit("logging.settings",
            $"engine={next.Engine.Enabled}; software={next.Software.Enabled}; crash={next.Crash.Enabled}; " +
            $"engineDays={next.Engine.RetentionDays}; softwareDays={next.Software.RetentionDays}; crashFiles={next.Crash.KeepFiles}; " +
            $"folder={next.Folder}");
        var previous = _loggingConfig;
        _loggingConfig = next.Clone();
        var folderChanged = !string.Equals(previous.Folder, _loggingConfig.Folder, StringComparison.OrdinalIgnoreCase);
        if (folderChanged || !SameSoftwareLoggingConfig(previous.Software, _loggingConfig.Software))
            _softwareLog.Configure(_cfg.StateRoot, _loggingConfig.Software, _loggingConfig.Folder);
        if (folderChanged || previous.Crash.Enabled != _loggingConfig.Crash.Enabled ||
            previous.Crash.KeepFiles != _loggingConfig.Crash.KeepFiles)
            CrashLog.Configure(_loggingConfig.Crash, _loggingConfig.Folder);

        var engineChanged = folderChanged || !SameEngineLoggingConfig(previous.Engine, _loggingConfig.Engine);
        lock (_logFileGate)
        {
            if (!_loggingConfig.Engine.Enabled && _logFile.IsOpen)
            {
                _logFile.EndRun("logging-disabled");
                _logFileEnded = true;
            }
            else if (_loggingConfig.Engine.Enabled && _logFileRunId > 0)
            {
                if (_logFile.IsOpen && engineChanged)
                {
                    _logFile.EndRun("settings-changed");
                    _logFileEnded = true;
                }
                if (!_logFile.IsOpen && (_launch.IsRunning || IsStarting))
                {
                    _logFileEnded = false;
                    BeginEngineLogLocked(_logFileRunId);
                }
            }
        }
        UpdateLogPathText();
    }

    private static bool SameEngineLoggingConfig(EngineLoggingConfig left, EngineLoggingConfig right) =>
        left.Enabled == right.Enabled &&
        left.RetentionDays == right.RetentionDays &&
        left.MaxFileBytes == right.MaxFileBytes &&
        left.MaxTotalBytes == right.MaxTotalBytes &&
        left.MaxFiles == right.MaxFiles;

    private static bool SameSoftwareLoggingConfig(SoftwareLoggingConfig left, SoftwareLoggingConfig right) =>
        left.Enabled == right.Enabled &&
        left.RetentionDays == right.RetentionDays &&
        left.MaxFileBytes == right.MaxFileBytes &&
        left.MaxTotalBytes == right.MaxTotalBytes &&
        left.MaxFiles == right.MaxFiles;

    private static bool SameLoggingConfig(LoggingConfig left, LoggingConfig right) =>
        left.Engine.Enabled == right.Engine.Enabled &&
        left.Engine.RetentionDays == right.Engine.RetentionDays &&
        left.Engine.MaxFileBytes == right.Engine.MaxFileBytes &&
        left.Engine.MaxTotalBytes == right.Engine.MaxTotalBytes &&
        left.Engine.MaxFiles == right.Engine.MaxFiles &&
        left.Software.Enabled == right.Software.Enabled &&
        left.Software.RetentionDays == right.Software.RetentionDays &&
        left.Software.MaxFileBytes == right.Software.MaxFileBytes &&
        left.Software.MaxTotalBytes == right.Software.MaxTotalBytes &&
        left.Software.MaxFiles == right.Software.MaxFiles &&
        string.Equals(left.Folder, right.Folder, StringComparison.OrdinalIgnoreCase) &&
        left.Crash.Enabled == right.Crash.Enabled &&
        left.Crash.KeepFiles == right.Crash.KeepFiles;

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
            runId, plan, () => _monitorVm?.SensorSnapshot(),
            (name, message, level) => Audit(name, message, level, runId));
        if (Owner is Visual owner) vm.Attach(owner);
        BenchVm = vm;
        return vm;
    }

    /// <summary>EM-01：监控页与独立壳共用单实例 VM；没有引擎会话也能看。</summary>
    private MonitorViewModel EnsureMonitorVm()
    {
        if (_monitorVm is not null) return _monitorVm;
        var vm = new MonitorViewModel(_launch, _ui, _cfg.StateRoot, _notifications);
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
                IsMonitorStandaloneOpen = false;
            };
            IsMonitorStandaloneOpen = true;
            if (owner is not null && !window.GeometryRestored) window.CenterOn(owner);
            // 不能用 Show(owner)：Windows 的 owned window 会随主窗一起最小化/隐藏。
            // 独立监控窗保持无 Owner，主窗缩到托盘时仍可见；退出由 BeginDispose 显式关闭。
            window.Show();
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
        var runId = _logFileRunId;
        Audit("logging.export_requested", $"runId={runId}");
        var hasDiskLog = runId > 0 && _logFile.GetRunFiles(runId).Count > 0;
        if (!hasDiskLog && LogLines.Count == 0) { SetStatus("日志为空，无可导出"); return; }

        var pathBox = new TextBox
        {
            Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                $"llm-launcher-log-{DateTime.Now:yyyyMMdd-HHmmss}.txt"),
            PlaceholderText = "输入或粘贴完整的 .txt 文件路径",
        };
        AutomationProperties.SetName(pathBox, "导出路径");
        var label = new TextBlock { Text = "保存位置" };
        label.Classes.Add("body");
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(label);
        body.Children.Add(pathBox);
        var choice = await _dialogs.ShowAsync("导出运行日志", body,
            "导出当前运行的全部磁盘分段；目标文件必须不存在，不会覆盖任何已有文件。",
            new DialogAction("取消", "cancel", ButtonVariant.Secondary),
            new DialogAction("导出", "export", ButtonVariant.Primary));
        if (!string.Equals(choice as string, "export", StringComparison.Ordinal)) return;
        var path = pathBox.Text.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(path)) { SetStatus("导出失败：保存位置为空", true); return; }

        string? createdPath = null;
        long writtenBytes = 0;
        var writtenLines = 0;
        try
        {
            var fullPath = Path.GetFullPath(path);
            if (File.Exists(fullPath))
                throw new IOException("目标文件已存在，请换一个文件名；导出不会覆盖已有文件。");

            // 路径对话框期间引擎可能继续输出、轮转或切换日志设置；关闭后才建立 flush 屏障并重新枚举。
            IReadOnlyList<string> runFiles = Array.Empty<string>();
            if (runId > 0)
            {
                if (!_logFile.FlushRun(runId, TimeSpan.FromSeconds(2)))
                {
                    Audit("logging.export_flush_timeout", $"runId={runId}; export aborted", "Warn", runId);
                    throw new TimeoutException("导出前日志刷新超时，未生成文件；请稍后重试。");
                }
                runFiles = _logFile.GetRunFiles(runId);
            }
            var uiLines = LogLines.Select(l => l.Text).ToArray();
            if (runFiles.Count == 0 && uiLines.Length == 0) { SetStatus("日志为空，无可导出"); return; }

            // CreateNew 同时保护原日志、其他运行日志和任意已有文件；失败时删除本次未完成的导出。
            await using (var output = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                createdPath = fullPath;
                var utf8 = new UTF8Encoding(false);
                if (runFiles.Count > 0)
                {
                    var buffer = new byte[81920];
                    foreach (var segment in runFiles)
                    {
                        var separator = utf8.GetBytes($"# ===== {Path.GetFileName(segment)} ====={Environment.NewLine}");
                        await output.WriteAsync(separator).ConfigureAwait(true);
                        writtenBytes += separator.Length;

                        // 每个分段只复制枚举时确定的字节前缀：活动文件后续追加不会让导出无限读取到 EOF。
                        var snapshotLength = new FileInfo(segment).Length;
                        await using var input = new FileStream(segment, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        var remaining = snapshotLength;
                        while (remaining > 0)
                        {
                            var count = (int)Math.Min(buffer.Length, remaining);
                            var read = await input.ReadAsync(buffer.AsMemory(0, count)).ConfigureAwait(true);
                            if (read <= 0) throw new EndOfStreamException($"分段在快照读取完成前被截断：{segment}");
                            await output.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(true);
                            writtenBytes += read;
                            remaining -= read;
                        }
                        var newline = utf8.GetBytes(Environment.NewLine);
                        await output.WriteAsync(newline).ConfigureAwait(true);
                        writtenBytes += newline.Length;
                    }
                }
                else
                {
                    await using var writer = new StreamWriter(output, utf8, 81920, leaveOpen: true);
                    foreach (var line in uiLines)
                    {
                        await writer.WriteLineAsync(line).ConfigureAwait(true);
                        writtenLines++;
                    }
                    await writer.FlushAsync().ConfigureAwait(true);
                }
                await output.FlushAsync().ConfigureAwait(true);
            }
            Audit("logging.exported", $"runId={runId}; segments={runFiles.Count}; bytes={writtenBytes}; uiLines={writtenLines}");
            SetStatus("已导出日志：" + fullPath);
        }
        catch (Exception ex)
        {
            if (createdPath is not null)
            {
                try { File.Delete(createdPath); } catch { }
            }
            Audit("logging.export_failed", ex.Message, "Error", runId);
            SetStatus("导出失败：" + ex.Message, true);
        }
    }

    private async Task ShowConfigWarningsAsync()
    {
        if (_warnCount == 0)
        {
            SetStatus("配置诊断：没有配置警告");
            await _dialogs.ShowAsync("配置诊断", "当前配置没有警告。", string.Empty,
                new[] { new DialogAction("确定", "ok", ButtonVariant.Primary) });
            return;
        }
        // 一条一段：拼成一行的长句在弹窗里会被截断，读不全。
        var body = new StackPanel { Spacing = 8 };
        foreach (var line in _warnLines)
        {
            var text = new TextBlock { Text = "· " + line, TextWrapping = TextWrapping.Wrap };
            text.Classes.Add("body");
            body.Children.Add(text);
        }
        await _dialogs.ShowAsync($"{_warnCount} 项配置警告", body, "可按提示在「目录设置」或「添加引擎」中修正。",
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
        if (string.IsNullOrWhiteSpace(dir))
        {
            SetStatus("目录尚未设置", true);
            return;
        }
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SetStatus("打开失败：" + ex.Message, true);
            _ = _dialogs.ShowAsync("打开失败", $"无法打开文件夹：{dir}\n{ex.Message}",
                string.Empty, new[] { new DialogAction("确定", "ok", ButtonVariant.Danger) });
        }
    }

    private string ResolveLogDirectorySafe()
    {
        var root = _cfg.StateRoot;
        string preferred;
        try { preferred = LogStorage.ResolveLogsRoot(root, _cfg.GetLoggingSettings().Folder); }
        catch { preferred = root; }
        if (string.IsNullOrWhiteSpace(preferred)) preferred = root;
        foreach (var candidate in new[] { preferred, root })
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            try
            {
                Directory.CreateDirectory(candidate);
                if (Directory.Exists(candidate)) return candidate;
            }
            catch { }
        }
        return string.IsNullOrWhiteSpace(root) ? Environment.CurrentDirectory : root;
    }

    private void OpenLogFolderSafe()
    {
        var dir = ResolveLogDirectorySafe();
        if (string.IsNullOrWhiteSpace(dir))
        {
            SetStatus("无法打开日志目录", true);
            return;
        }
        OpenFolder(dir);
    }

    private static string LauncherProductVersion()
    {
        var assembly = typeof(MainViewModel).Assembly;
        var info = assembly.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return string.IsNullOrWhiteSpace(info)
            ? assembly.GetName().Version?.ToString(3) ?? "0.0.0"
            : info;
    }

    private List<string> CollectRecentErrors()
    {
        var lines = new List<string>();
        try
        {
            var snapshot = _launch.Output.Snapshot();
            if (snapshot.RunId > 0)
            {
                var entries = _launch.Output.EntriesAfter(snapshot.RunId, snapshot.FirstSeq - 1);
                lines.AddRange(entries.Where(e => e.Level == EngineLogLevel.Error).Select(e => e.Text));
            }
        }
        catch { }
        if (lines.Count == 0)
            lines.AddRange(LogLines.Where(l => l.Level == EngineLogLevel.Error).Select(l => l.Text));
        if (lines.Count == 0)
        {
            var path = _logFile.Path;
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                try
                {
                    lines.AddRange(File.ReadLines(path).TakeLast(400)
                        .Where(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)
                            || l.Contains("exception", StringComparison.OrdinalIgnoreCase)
                            || l.Contains("fatal", StringComparison.OrdinalIgnoreCase)
                            || l.Contains("panic", StringComparison.OrdinalIgnoreCase)
                            || l.Contains("失败", StringComparison.Ordinal)
                            || l.Contains("错误", StringComparison.Ordinal)
                            || l.Contains("异常", StringComparison.Ordinal)));
                }
                catch { }
            }
        }
        return DiagnosticsPackage.TakeRecentErrors(lines).ToList();
    }

    private DiagnosticsContext BuildDiagnosticsContext(string title, string message, string hint,
        LaunchPlan? plan, int? exitCode)
    {
        var gpu = SystemSampler.ProbeGpu();
        return new DiagnosticsContext
        {
            LauncherVersion = LauncherProductVersion(),
            Timestamp = DateTimeOffset.Now,
            FailureTitle = title,
            FailureMessage = message,
            FailureHint = hint,
            ExitCode = exitCode,
            EngineDisplay = plan?.EngineDisplay ?? _selEngine?.Display ?? string.Empty,
            ModelDisplay = plan?.ModelDisplay ?? _selModel?.Display ?? string.Empty,
            Preset = plan?.ParameterTier ?? string.Empty,
            BinaryPath = plan?.BinaryPath ?? string.Empty,
            ModelPath = plan?.ModelPath ?? string.Empty,
            Endpoint = plan?.Endpoint?.Display ?? string.Empty,
            Arguments = plan?.Arguments ?? Array.Empty<string>(),
            Environment = plan?.Environment ?? new Dictionary<string, string>(),
            GpuName = gpu?.Name ?? string.Empty,
            VramFreeMib = gpu?.FreeMib,
            VramTotalMib = gpu?.TotalMib,
            LogsDirectory = ResolveLogDirectorySafe(),
            EngineLogPath = _logFile.Path,
            RecentErrors = CollectRecentErrors(),
            ApiKey = plan?.ApiKey,
        };
    }

    private async Task ShowFailureDialogAsync(string title, string message, string hint,
        LaunchPlan? plan, int? exitCode)
    {
        var secrets = plan?.ApiKey is null ? null : new[] { plan.ApiKey };
        var redactedMessage = DiagnosticsPackage.Redact(message, secrets);
        var redactedHint = DiagnosticsPackage.Redact(hint, secrets);
        var result = await _dialogs.ShowAsync(title, redactedMessage, redactedHint,
            new DialogAction("复制错误", "copy", ButtonVariant.Secondary),
            new DialogAction("打开日志目录", "logs", ButtonVariant.Secondary),
            new DialogAction("导出脱敏诊断包", "export", ButtonVariant.Primary),
            new DialogAction("关闭", "close", ButtonVariant.Ghost));
        switch (result as string)
        {
            case "copy":
                await CopyFailureErrorAsync(title, redactedMessage, redactedHint);
                break;
            case "logs":
                OpenLogFolderSafe();
                break;
            case "export":
                ExportDiagnosticsSafe(title, message, hint, plan, exitCode);
                break;
        }
    }

    private async Task CopyFailureErrorAsync(string title, string message, string hint)
    {
        var text = string.IsNullOrWhiteSpace(hint)
            ? title + Environment.NewLine + message
            : title + Environment.NewLine + message + Environment.NewLine + hint;
        try
        {
            var top = Owner is null ? null : TopLevel.GetTopLevel(Owner);
            var clipboard = top?.Clipboard;
            if (clipboard is null) throw new InvalidOperationException("剪贴板不可用");
            await clipboard.SetTextAsync(text);
            SetStatus("已复制错误信息");
            Announce("已复制", "错误信息已复制到剪贴板。");
        }
        catch (Exception)
        {
            SetStatus("复制失败：剪贴板不可用", true);
            Announce("复制失败", "剪贴板暂不可用，请重试。", NotificationType.Error);
        }
    }

    private void ExportDiagnosticsSafe(string title, string message, string hint, LaunchPlan? plan, int? exitCode)
    {
        try
        {
            var context = BuildDiagnosticsContext(title, message, hint, plan, exitCode);
            var outputDir = Path.Combine(_cfg.StateRoot, "diagnostics");
            var path = DiagnosticsPackage.ExportZip(context, outputDir);
            Audit("diagnostics.exported", $"file={Path.GetFileName(path)}");
            SetStatus("已导出脱敏诊断包：" + path);
            Announce("已导出诊断包", path);
        }
        catch (Exception ex)
        {
            SetStatus("导出诊断包失败：" + ex.Message, true);
            Announce("导出失败", ex.Message, NotificationType.Error);
        }
    }

    public ValueTask DisposeAsync() => DisposeAsync(null);

    public ValueTask DisposeAsync(TimeSpan? shutdownBudget)
    {
        lock (_disposeGate)
        {
            _disposeTask ??= DisposeCoreAsync(shutdownBudget ?? TimeSpan.FromSeconds(10));
            return new ValueTask(_disposeTask);
        }
    }

    public void Dispose()
        => DisposeAsync().AsTask().GetAwaiter().GetResult();

    private async Task DisposeCoreAsync(TimeSpan shutdownBudget)
    {
        var disposeDeadline = DateTime.UtcNow + (shutdownBudget > TimeSpan.Zero ? shutdownBudget : TimeSpan.Zero);
        if (!BeginDispose()) return;
        try
        {
            // 停止最多占 4 秒；引擎日志排空使用同一个 deadline 的真实剩余时间，不再固定叠加 5 秒。
            var stopBudget = shutdownBudget < TimeSpan.FromSeconds(4) ? shutdownBudget : TimeSpan.FromSeconds(4);
            if (stopBudget < TimeSpan.Zero) stopBudget = TimeSpan.Zero;
            var stopDeadline = DateTime.UtcNow + stopBudget;
            var stopTask = _launch.StopAsync();
            var stopDelay = stopDeadline - DateTime.UtcNow;
            var completed = await Task.WhenAny(stopTask,
                    Task.Delay(stopDelay > TimeSpan.Zero ? stopDelay : TimeSpan.Zero))
                .ConfigureAwait(false);
            StopResult result;
            if (completed != stopTask)
            {
                _ = stopTask.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                result = new StopResult(false, true, null, "shutdown stop timeout");
            }
            else
            {
                result = await stopTask.ConfigureAwait(false);
                if (!result.Success)
                {
                    _logFile.Write("# shutdown stop failed: " + (result.Error ?? "process still running"));
                    var retry = _launch.StopAsync();
                    var retryRemaining = stopDeadline - DateTime.UtcNow;
                    var retryDone = await Task.WhenAny(retry,
                            Task.Delay(retryRemaining > TimeSpan.Zero ? retryRemaining : TimeSpan.Zero))
                        .ConfigureAwait(false);
                    if (retryDone != retry)
                    {
                        _ = retry.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                        Audit("shutdown.stop_timeout", "停止引擎重试超时", "Error", _launch.CurrentRunId);
                    }
                    else
                    {
                        var retryResult = await retry.ConfigureAwait(false);
                        if (!retryResult.Success)
                        {
                            _logFile.Write("# shutdown retry failed: " + (retryResult.Error ?? "process still running"));
                            Audit("shutdown.stop_failed", retryResult.Error ?? "process still running", "Error", _launch.CurrentRunId);
                        }
                    }
                }
            }
            if (completed != stopTask)
                Audit("shutdown.stop_timeout", "停止引擎超时，进入日志排空", "Error", _launch.CurrentRunId);
        }
        catch (Exception ex)
        {
            Audit("shutdown.exception", ex.Message, "Error", _launch.CurrentRunId);
        }
        finally
        {
            var remaining = disposeDeadline - DateTime.UtcNow;
            if (_monitorDisposeTask is { } monitorDispose && remaining > TimeSpan.Zero)
            {
                var monitorBudget = remaining < TimeSpan.FromSeconds(3) ? remaining : TimeSpan.FromSeconds(3);
                var monitorFinished = await Task.WhenAny(monitorDispose, Task.Delay(monitorBudget)).ConfigureAwait(false);
                if (monitorFinished == monitorDispose)
                {
                    try { await monitorDispose.ConfigureAwait(false); }
                    catch (Exception ex) { Audit("monitor.dispose_error", ex.Message, "Error"); }
                }
                else
                {
                    _ = monitorDispose.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                    Audit("monitor.dispose_timeout", "硬件采样线程退出超时", "Error");
                }
            }
            remaining = disposeDeadline - DateTime.UtcNow;
            FinishDispose(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
        }
    }

    private bool BeginDispose()
    {
        if (_disposed) return false;
        _closing = true;
        _disposed = true;
        _clientConnection?.Dispose();
        _smokeTest?.Dispose();
        CancelRefresh();
        StopProbe();
        try { _logTimer.Stop(); } catch (ObjectDisposedException) { }
        try { _metricsTimer.Stop(); } catch (ObjectDisposedException) { }
        // EM-01：VM 归主窗所有，退出时发起异步 Dispose；独立监控壳只 Detach（它的 Closed 负责存几何）。
        try { _monitorWindow?.Close(); } catch { }
        try { _benchVm?.Dispose(); } catch { }
        try { _monitorDisposeTask = _monitorVm?.DisposeAsync().AsTask(); }
        catch (Exception ex) { Audit("monitor.dispose_error", ex.Message, "Error"); }
        return true;
    }

    private void FinishDispose(TimeSpan logDrainBudget)
    {
        EndEngineLog(_launch.CurrentRunId, "app-shutdown", _launch.CurrentRun?.ExitCode);
        // 先停生产者，再 CompleteAdding/排空；否则迟到输出可能在 drain 结束后继续入队。
        try { _launch.Output.LineAdded -= OnOutputLineAdded; } catch { }
        try { _launch.Output.SessionChanged -= OnOutputSessionChanged; } catch { }
        try { _launch.Exited -= OnEngineExited; } catch { }
        try { _launch.RunChanged -= OnRunChanged; } catch { }
        try { _logFile.Dispose(logDrainBudget); }
        finally
        {
            Audit("shutdown.log_drained", $"degraded={_engineLogDegraded}", _engineLogDegraded ? "Warn" : "Info");
        }
    }
}
