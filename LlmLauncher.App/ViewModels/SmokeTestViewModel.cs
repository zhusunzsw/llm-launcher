using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Threading;
using LlmLauncher.Core;

namespace LlmLauncher.ViewModels;

public sealed class SmokeStageItem : ObservableObject
{
    private string _status = "待测试";
    private string _detail = string.Empty;

    public SmokeStageItem(string title) => Title = title;
    public string Title { get; }

    public string Status
    {
        get => _status;
        set { if (SetProperty(ref _status, value)) Raise(nameof(DisplayText)); }
    }

    public string Detail
    {
        get => _detail;
        set { if (SetProperty(ref _detail, value)) Raise(nameof(DisplayText)); }
    }

    public string DisplayText => _detail.Length > 0 ? _status + " · " + _detail : _status;
}

/// <summary>
/// 测试页一键冒烟测试：复用 ClientConnectionCheck 的固定短提示，按阶段检查
/// 进程已起 / 模型就绪 / API 可达 / 推理成功，不发送任何用户数据。
/// </summary>
public sealed class SmokeTestViewModel : ObservableObject, IDisposable
{
    private readonly LauncherService _launch;
    private CancellationTokenSource? _cts;
    private bool _disposed;
    private bool _isRunning;
    private string _statusText = "未开始。点击「开始冒烟测试」检查当前服务；不会发送用户数据。";

    public SmokeTestViewModel(LauncherService launch)
    {
        _launch = launch;
        Stages = new ObservableCollection<SmokeStageItem>
        {
            new("进程已起"),
            new("模型就绪"),
            new("API 可达"),
            new("推理成功"),
        };
        RunCommand = new RelayCommand(_ => _ = RunAsync(), _ => !IsRunning && !_disposed);
        CancelCommand = new RelayCommand(_ => Cancel(), _ => IsRunning);
    }

    public ObservableCollection<SmokeStageItem> Stages { get; }
    public ICommand RunCommand { get; }
    public ICommand CancelCommand { get; }

    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }
    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (!SetProperty(ref _isRunning, value)) return;
            (RunCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (CancelCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }
    }

    private void ResetStages()
    {
        foreach (var stage in Stages)
        {
            stage.Status = "待测试";
            stage.Detail = string.Empty;
        }
    }

    private void Fail(int stageIndex, string reason)
    {
        Stages[stageIndex].Status = "失败";
        Stages[stageIndex].Detail = reason;
        for (var i = stageIndex + 1; i < Stages.Count; i++)
        {
            Stages[i].Status = "跳过";
            Stages[i].Detail = string.Empty;
        }
        StatusText = "冒烟测试未通过：" + reason;
    }

    private void SkipRemaining(int stageIndex)
    {
        for (var i = stageIndex; i < Stages.Count; i++)
        {
            if (Stages[i].Status is "通过" or "失败") continue;
            Stages[i].Status = "已取消";
            Stages[i].Detail = string.Empty;
        }
    }

    private async Task RunAsync()
    {
        if (IsRunning || _disposed) return;
        var cts = new CancellationTokenSource();
        _cts = cts;
        IsRunning = true;
        ResetStages();
        StatusText = "正在冒烟测试…";
        var stage = 0;
        try
        {
            // 1) 进程已起：运行中直接通过；启动中最多等 15 秒。
            Stages[0].Status = "检查中…";
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
            ActiveRun? run = null;
            while (true)
            {
                var current = _launch.CurrentRun;
                if (current is { State: RunState.Running } && _launch.IsRunning) { run = current; break; }
                if (current is not { State: RunState.Starting } || !_launch.IsRunning ||
                    DateTime.UtcNow >= deadline) break;
                await Task.Delay(200, cts.Token);
            }
            if (run is null) { Fail(0, "服务未启动，请先在准备页启动服务。"); return; }
            Stages[0].Status = "通过";
            Stages[0].Detail = "引擎进程运行中 · #" + run.RunId;
            var runId = run.RunId;
            var plan = run.Plan;
            var info = ClientConnectionInfo.FromPlan(plan);
            if (plan?.Endpoint is not { } endpoint || info is null)
            {
                stage = 1;
                Fail(stage, "当前引擎没有可识别的服务端点。");
                return;
            }

            // 2) 模型就绪：与主窗同一套 HTTP /v1/models 就绪口径。
            stage = 1;
            Stages[1].Status = "等待中…";
            var ready = await ReadyProbe.WaitAsync(endpoint, plan.ApiKey, TimeSpan.FromSeconds(45), cts.Token);
            if (runId != _launch.CurrentRunId) { Fail(stage, "会话已变化，请重新开始冒烟测试。"); return; }
            if (!ready.Ready) { Fail(stage, ready.Reason); return; }
            Stages[1].Status = "通过";
            Stages[1].Detail = string.IsNullOrWhiteSpace(ready.ModelId) ? "服务已应答 /v1/models" : ready.ModelId;
            info = info.WithModelId(ready.ModelId);

            // 3) API 可达：读取模型列表（不发送生成请求）。
            stage = 2;
            Stages[2].Status = "检查中…";
            var models = await ClientConnectionCheck.ReadModelsAsync(info, cts.Token, TimeSpan.FromSeconds(15));
            if (runId != _launch.CurrentRunId) { Fail(stage, "会话已变化，请重新开始冒烟测试。"); return; }
            if (models.Outcome != ClientConnectionOutcome.Success || !models.ModelsAvailable)
            {
                Fail(stage, models.Message);
                return;
            }
            Stages[2].Status = "通过";
            Stages[2].Detail = "/v1/models 可读";
            info = info.WithModelId(models.ModelId);

            // 4) 推理成功：固定短提示（Reply with OK only.），最多 8 token，不携带用户数据。
            stage = 3;
            Stages[3].Status = "生成中…";
            var progress = new Progress<ClientConnectionProgress>(p =>
            {
                if (_disposed || !ReferenceEquals(_cts, cts)) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_disposed && ReferenceEquals(_cts, cts)) Stages[3].Detail = p.Message;
                });
            });
            var result = await ClientConnectionCheck.CheckAsync(info, progress, cts.Token, TimeSpan.FromSeconds(45));
            if (runId != _launch.CurrentRunId) { Fail(stage, "会话已变化，请重新开始冒烟测试。"); return; }
            if (result.Outcome == ClientConnectionOutcome.Success && result.ReceivedFirstToken && result.StreamCompleted)
            {
                Stages[3].Status = "通过";
                Stages[3].Detail = result.FirstTokenMilliseconds is { } ms ? $"首字 {ms:N0} ms" : "生成正常结束";
                StatusText = "冒烟测试通过：进程已起 · 模型就绪 · API 可达 · 推理成功。";
            }
            else if (result.Outcome == ClientConnectionOutcome.Cancelled)
            {
                Stages[3].Status = "已取消";
                Stages[3].Detail = string.Empty;
                StatusText = "已取消冒烟测试。";
            }
            else
            {
                Fail(stage, result.Message);
            }
        }
        catch (OperationCanceledException)
        {
            SkipRemaining(stage);
            StatusText = "已取消冒烟测试。";
        }
        catch (Exception)
        {
            if (!_disposed)
            {
                SkipRemaining(stage);
                StatusText = "冒烟测试未完成，请重试或查看引擎日志。";
            }
        }
        finally
        {
            if (ReferenceEquals(_cts, cts)) { _cts = null; IsRunning = false; }
            cts.Dispose();
        }
    }

    private void Cancel()
    {
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
        IsRunning = false;
    }
}
