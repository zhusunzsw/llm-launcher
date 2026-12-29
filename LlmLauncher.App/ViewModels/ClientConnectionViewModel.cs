using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Threading;
using LlmLauncher.Core;

namespace LlmLauncher.ViewModels;

/// <summary>运行页连接工具；只使用运行计划，所有异步结果都核对会话与操作身份。</summary>
public sealed class ClientConnectionViewModel : ObservableObject, IDisposable
{
    private readonly LauncherService _launch;
    private ClientConnectionInfo? _connection;
    private CancellationTokenSource? _operation;
    private long _runId;
    private bool _disposed;
    private bool _isBusy;
    private bool _manuallyChecked;
    private int _statusVersion;
    private int _copyFeedbackVersion;
    private string _copyFeedbackText = string.Empty;
    private string _sessionText = "未运行服务";
    private string _statusText = "启动服务后可读取客户端连接信息。";
    private int _selectedPresetIndex;

    public ClientConnectionViewModel(LauncherService launch)
    {
        _launch = launch;
        RefreshCommand = new RelayCommand(_ => _ = RunAsync(false), _ => CanOperate && !IsBusy);
        VerifyCommand = new RelayCommand(_ => _ = RunAsync(true), _ => CanOperate && !IsBusy);
        CancelCommand = new RelayCommand(_ => Cancel(), _ => IsBusy);
        CopyBaseUrlCommand = new RelayCommand(_ => _ = CopyAsync(PresetBaseUrl, BaseUrlFieldLabel), _ => CanOperate);
        CopyModelIdCommand = new RelayCommand(_ => _ = CopyAsync(ModelId, "模型 ID"), _ => CanOperate && HasModelId);
        CopyApiKeyCommand = new RelayCommand(_ => _ = CopyAsync(_connection?.GetApiKeyForExplicitCopy() ?? string.Empty, "会话密钥"),
            _ => CanOperate && _connection?.HasApiKey == true);
        CopyExampleCommand = new RelayCommand(_ => _ = CopyAsync(_connection?.BuildPowerShellExample() ?? string.Empty, "调用示例"),
            _ => CanOperate && HasModelId);
        CopyPresetCommand = new RelayCommand(_ => _ = CopyAsync(_connection is null ? string.Empty : SelectedPreset.BuildConfigText(_connection), "客户端配置"),
            _ => CanOperate && HasModelId);
        _launch.RunChanged += OnRunChanged;
        ApplyCurrentRun();
    }

    public Func<string, Task>? CopyTextAsync { get; set; }
    public ICommand RefreshCommand { get; }
    public ICommand VerifyCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand CopyBaseUrlCommand { get; }
    public ICommand CopyModelIdCommand { get; }
    public ICommand CopyApiKeyCommand { get; }
    public ICommand CopyExampleCommand { get; }
    public ICommand CopyPresetCommand { get; }
    public IReadOnlyList<ClientConnectionPreset> ClientPresets => ClientConnectionPreset.All;
    public int SelectedPresetIndex
    {
        get => _selectedPresetIndex;
        set
        {
            if (value < 0 || value >= ClientConnectionPreset.All.Count || !SetProperty(ref _selectedPresetIndex, value)) return;
            RefreshInformation();
        }
    }
    private ClientConnectionPreset SelectedPreset =>
        ClientConnectionPreset.All[Math.Clamp(_selectedPresetIndex, 0, ClientConnectionPreset.All.Count - 1)];
    public string PresetName => SelectedPreset.DisplayName;
    public string PresetSettingsPath => SelectedPreset.SettingsPath;
    public string BaseUrlFieldLabel => SelectedPreset.BaseUrlFieldLabel;
    public string ModelIdFieldLabel => SelectedPreset.ModelIdFieldLabel;
    public string ApiKeyFieldLabel => SelectedPreset.ApiKeyFieldLabel;
    public string PresetBaseUrl => _connection is null ? "—" : SelectedPreset.ResolveBaseUrl(_connection);
    public string BaseUrl => _connection?.BaseUrl ?? "—";
    public string ModelId => HasModelId ? _connection!.ModelId : "—";
    public bool HasModelId => !string.IsNullOrWhiteSpace(_connection?.ModelId);
    public string AuthenticationText => _connection is null ? "—" :
        _connection.HasApiKey ? "Bearer · ***" : "未配置密钥";
    public string SessionText { get => _sessionText; private set => SetProperty(ref _sessionText, value); }
    public string StatusText { get => _statusText; private set { if (SetProperty(ref _statusText, value)) _statusVersion++; } }
    public string CopyFeedbackText
    {
        get => _copyFeedbackText;
        private set
        {
            if (SetProperty(ref _copyFeedbackText, value)) Raise(nameof(HasCopyFeedback));
        }
    }
    public bool HasCopyFeedback => CopyFeedbackText.Length > 0;
    public bool IsBusy { get => _isBusy; private set { if (SetProperty(ref _isBusy, value)) RefreshCommands(); } }
    private bool CanOperate => !_disposed && _connection is not null &&
        _launch.CurrentRun is { State: RunState.Running } run && run.RunId == _runId;

    public void UpdateKnownModel(long runId, string? modelId)
    {
        if (!CanOperate || _runId != runId || _manuallyChecked || IsBusy || string.IsNullOrWhiteSpace(modelId)) return;
        if (modelId.Length > 512 || modelId.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0) return;
        _connection = _connection!.WithModelId(modelId);
        StatusText = "模型列表可读；可复制连接信息，或手动验证生成。";
        RefreshInformation();
    }

    private void OnRunChanged(ActiveRun? run)
        => Dispatcher.UIThread.Post(() => { if (!_disposed) ApplyCurrentRun(); });

    private void ApplyCurrentRun()
    {
        var run = _launch.CurrentRun;
        var available = run is { State: RunState.Running, Plan.Endpoint: not null };
        if (available && _runId == run!.RunId && _connection is not null) return;
        CancelAndClear();
        _runId = run?.RunId ?? 0;
        _manuallyChecked = false;
        _connection = available ? ClientConnectionInfo.FromPlan(run!.Plan) : null;
        SessionText = available ? run!.Plan!.EngineDisplay + " · " + run.Plan.ModelDisplay + " · #" + run.RunId :
            run?.State == RunState.Starting ? "服务正在启动" : "未运行可连接的服务";
        StatusText = available ? "等待服务就绪；也可点击刷新连接信息。" :
            run is { State: RunState.Running, Plan.Endpoint: null } ? "当前引擎未提供可识别的服务端点。" :
            "启动服务后可读取客户端连接信息。";
        RefreshInformation();
    }

    private async Task RunAsync(bool generate)
    {
        if (!CanOperate || IsBusy) return;
        var info = _connection!;
        var runId = _runId;
        var operation = new CancellationTokenSource();
        _manuallyChecked = true;
        _operation = operation;
        IsBusy = true;
        StatusText = generate ? "正在读取模型列表，准备生成自检…" : "正在读取模型列表…";
        var progress = new Progress<ClientConnectionProgress>(p =>
        {
            if (!IsCurrent(operation, runId)) return;
            StatusText = p.Message;
            if (!string.IsNullOrWhiteSpace(p.ModelId))
            {
                _connection = info.WithModelId(p.ModelId);
                RefreshInformation();
            }
        });
        try
        {
            var result = generate
                ? await ClientConnectionCheck.CheckAsync(info, progress, operation.Token)
                : await ClientConnectionCheck.ReadModelsAsync(info, operation.Token);
            if (!IsCurrent(operation, runId)) return;
            _connection = info.WithModelId(result.ModelsAvailable ? result.ModelId : null);
            StatusText = result.Message;
            if (generate && result.FirstTokenMilliseconds is { } milliseconds)
                StatusText += " · 首字 " + milliseconds.ToString("N0") + " ms";
            RefreshInformation();
        }
        catch (Exception)
        {
            if (IsCurrent(operation, runId)) StatusText = "连接检查未完成，请重试或查看引擎日志。";
        }
        finally
        {
            if (ReferenceEquals(_operation, operation)) { _operation = null; IsBusy = false; }
            operation.Dispose();
        }
    }

    private bool IsCurrent(CancellationTokenSource operation, long runId) => !_disposed &&
        ReferenceEquals(_operation, operation) && CanOperate && _runId == runId;

    private void Cancel()
    {
        try { _operation?.Cancel(); } catch (ObjectDisposedException) { }
        if (IsBusy) StatusText = "正在取消自检…";
    }

    private void CancelAndClear()
    {
        var operation = _operation;
        _operation = null;
        try { operation?.Cancel(); } catch (ObjectDisposedException) { }
        _copyFeedbackVersion++;
        CopyFeedbackText = string.Empty;
        IsBusy = false;
    }

    private async Task CopyAsync(string value, string label)
    {
        if (!CanOperate || string.IsNullOrEmpty(value) || CopyTextAsync is null) return;
        var runId = _runId;
        var connection = _connection;
        var version = ++_copyFeedbackVersion;
        bool Current() => CanOperate && _runId == runId && ReferenceEquals(connection, _connection) && version == _copyFeedbackVersion;
        try
        {
            await CopyTextAsync(value);
            if (Current())
            {
                CopyFeedbackText = $"已复制 {label}";
                _ = ClearCopyFeedbackAsync(version);
            }
        }
        catch (Exception)
        {
            if (Current())
            {
                CopyFeedbackText = "复制失败，剪贴板暂不可用。";
                _ = ClearCopyFeedbackAsync(version);
            }
        }
    }

    private async Task ClearCopyFeedbackAsync(int version)
    {
        await Task.Delay(1600);
        if (_disposed || version != _copyFeedbackVersion) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed && version == _copyFeedbackVersion) CopyFeedbackText = string.Empty;
        });
    }

    private void RefreshInformation()
    {
        Raise(nameof(BaseUrl)); Raise(nameof(ModelId)); Raise(nameof(HasModelId)); Raise(nameof(AuthenticationText));
        Raise(nameof(PresetName)); Raise(nameof(PresetSettingsPath)); Raise(nameof(BaseUrlFieldLabel));
        Raise(nameof(ModelIdFieldLabel)); Raise(nameof(ApiKeyFieldLabel)); Raise(nameof(PresetBaseUrl));
        RefreshCommands();
    }

    private void RefreshCommands()
    {
        foreach (var command in new[] { RefreshCommand, VerifyCommand, CancelCommand, CopyBaseUrlCommand,
                     CopyModelIdCommand, CopyApiKeyCommand, CopyExampleCommand, CopyPresetCommand })
            (command as RelayCommand)?.RaiseCanExecuteChanged();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _launch.RunChanged -= OnRunChanged;
        CancelAndClear();
        _connection = null;
        CopyTextAsync = null;
    }
}
