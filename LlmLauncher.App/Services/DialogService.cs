using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
using TKCode.Arc;
using LlmLauncher.Core;
using LlmLauncher.Dialogs;

namespace LlmLauncher.Services;

/// <summary>关窗三按钮的结果；Arc 的 Escape / 遮罩 / 关闭按钮返回 null，与「取消」同分支。</summary>
public enum CloseChoice { Minimize, Exit, Cancel }

/// <summary>所有模态交互的唯一入口。禁止 MessageBox / TaskDialog：一律走 Arc Dialog。</summary>
public interface IDialogService
{
    void Attach(Visual owner);
    Task<bool> ConfirmAsync(string title, string description, string confirmText, string cancelText,
        bool isDanger = false);
    Task<bool> ConfirmAsync(Visual owner, string title, string description, string confirmText, string cancelText,
        bool isDanger = false);
    Task<object?> ShowAsync(string title, object content, string description, params DialogAction[] actions);
    Task<object?> ShowAsync(Visual owner, string title, object content, string description,
        params DialogAction[] actions);
    Task<CloseChoice> ShowCloseAsync(bool hasRunningEngine, bool hasRunningBench);
    void RegisterEnvironmentDialog(EnvDialog dialog);
    Task<Dictionary<string, string>?> EditEnvironmentAsync(string modelDisplay,
        IEnumerable<KeyValuePair<string, string>> current);
    void RegisterDirectoryDialog(DirectoryDialog dialog);
    Task<DirectoryEditResult?> EditDirectoriesAsync(DirectoryEditRequest request);
    void RegisterElectricityDialog(ElectricityDialog dialog);
    Task<ElectricityEditResult?> EditElectricityAsync(ElectricityEditRequest request);
    void RegisterLoggingSettingsDialog(LoggingSettingsDialog dialog);
    Task<LoggingConfig?> EditLoggingSettingsAsync(LoggingConfig current, string? stateRoot = null);
    void RegisterEngineDialog(EngineDialog dialog);
    Task<EngineEditResult?> EditEngineAsync(IReadOnlyDictionary<string, EngineConfig> existing,
        string? editKey = null, EngineConfig? editConfig = null);
}

/// <summary>把 Arc 的 Dialog.ConfirmAsync / Dialog.ShowAsync 收在一处，
/// owner 由主窗在 Initialize 时注入 —— VM 只依赖 <see cref="IDialogService"/>，不再直接引用 Arc 弹窗 API。</summary>
public sealed class DialogService : IDialogService
{
    private const string ConfirmResult = "confirm";
    private Visual? _owner;
    private EnvDialog? _envDialog;
    private DirectoryDialog? _directoryDialog;
    private ElectricityDialog? _electricityDialog;
    private LoggingSettingsDialog? _loggingSettingsDialog;
    private EngineDialog? _engineDialog;

    public void Attach(Visual owner) => _owner = owner;

    public void RegisterEnvironmentDialog(EnvDialog dialog) => _envDialog = dialog;

    public void RegisterDirectoryDialog(DirectoryDialog dialog) => _directoryDialog = dialog;

    public void RegisterElectricityDialog(ElectricityDialog dialog) => _electricityDialog = dialog;

    public void RegisterLoggingSettingsDialog(LoggingSettingsDialog dialog) => _loggingSettingsDialog = dialog;
    public void RegisterEngineDialog(EngineDialog dialog) => _engineDialog = dialog;

    public async Task<bool> ConfirmAsync(string title, string description, string confirmText, string cancelText,
        bool isDanger = false)
    {
        if (_owner is null) return false;
        return await ConfirmAsync(_owner, title, description, confirmText, cancelText, isDanger)
            .ConfigureAwait(true);
    }

    public Task<bool> ConfirmAsync(Visual owner, string title, string description, string confirmText,
        string cancelText, bool isDanger = false)
        => OnUiAsync(async () =>
        {
            var result = await Dialog.ShowAsync(owner, title, BuildConfirmationBody(title, description),
                    string.Empty,
                    new DialogAction(cancelText, "cancel", ButtonVariant.Secondary),
                    new DialogAction(confirmText, ConfirmResult,
                        isDanger ? ButtonVariant.Danger : ButtonVariant.Primary))
                .ConfigureAwait(true);
            return string.Equals(result as string, ConfirmResult, StringComparison.Ordinal);
        });

    /// <summary>
    /// 所有弹窗都必须在 UI 线程上发起：Arc 的 Dialog / Alert 会把 Title 与模板绑定挂在控件上，
    /// 从后台线程建控件/写属性会走到 <c>ModalSurface.get_Title</c> 的线程校验，
    /// 抛 InvalidOperationException 直接把进程带走（2026-11-26 测速闪退即此路径）。
    /// 这里兜底一次：调用方忘了回 UI 线程也不会崩。
    /// </summary>
    private static Task<T> OnUiAsync<T>(Func<Task<T>> body)
    {
        if (Dispatcher.UIThread.CheckAccess()) return body();
        return Dispatcher.UIThread.InvokeAsync(body);
    }

    public async Task<object?> ShowAsync(string title, object content, string description,
        params DialogAction[] actions)
    {
        if (_owner is null) return null;
        return await ShowAsync(_owner, title, content, description, actions).ConfigureAwait(true);
    }

    public Task<object?> ShowAsync(Visual owner, string title, object content, string description,
        params DialogAction[] actions)
        => OnUiAsync(async () => await Dialog.ShowAsync(owner, title, content, description, actions)
            .ConfigureAwait(true));

    /// <summary>关窗三按钮。Esc / 遮罩 / 关闭按钮都返回 null —— 与「取消」同一分支。
    /// 说明按真实后台任务（引擎/测速）分支；按钮统一叫「最小化到托盘」。</summary>
    public async Task<CloseChoice> ShowCloseAsync(bool hasRunningEngine, bool hasRunningBench)
    {
        var description = hasRunningEngine || hasRunningBench
            ? "最小化到托盘（后台任务继续运行），还是退出程序？"
            : "最小化到托盘，还是退出程序？";
        var result = await ShowAsync("本地大模型启动器", "关闭窗口", description,
            new DialogAction("最小化到托盘", "minimize", ButtonVariant.Secondary),
            new DialogAction("退出", "exit", ButtonVariant.Primary),
            new DialogAction("取消", "cancel", ButtonVariant.Ghost));
        return result switch
        {
            "minimize" => CloseChoice.Minimize,
            "exit" => CloseChoice.Exit,
            _ => CloseChoice.Cancel,
        };
    }

    public Task<Dictionary<string, string>?> EditEnvironmentAsync(string modelDisplay,
        IEnumerable<KeyValuePair<string, string>> current)
    {
        if (_envDialog is null || _owner is null) return Task.FromResult<Dictionary<string, string>?>(null);
        return OnUiAsync(async () => await _envDialog.EditAsync(_owner, modelDisplay, current)
            .ConfigureAwait(true));
    }

    public Task<DirectoryEditResult?> EditDirectoriesAsync(DirectoryEditRequest request)
    {
        if (_directoryDialog is null || _owner is null) return Task.FromResult<DirectoryEditResult?>(null);
        return OnUiAsync(async () => await _directoryDialog.EditAsync(_owner, request).ConfigureAwait(true));
    }

    public Task<ElectricityEditResult?> EditElectricityAsync(ElectricityEditRequest request)
    {
        if (_electricityDialog is null || _owner is null) return Task.FromResult<ElectricityEditResult?>(null);
        return OnUiAsync(async () => await _electricityDialog.EditAsync(_owner, request).ConfigureAwait(true));
    }

    public Task<LoggingConfig?> EditLoggingSettingsAsync(LoggingConfig current, string? stateRoot = null)
    {
        if (_loggingSettingsDialog is null || _owner is null) return Task.FromResult<LoggingConfig?>(null);
        return OnUiAsync(async () => await _loggingSettingsDialog.EditAsync(_owner, current, stateRoot).ConfigureAwait(true));
    }

    public Task<EngineEditResult?> EditEngineAsync(IReadOnlyDictionary<string, EngineConfig> existing,
        string? editKey = null, EngineConfig? editConfig = null)
    {
        if (_engineDialog is null || _owner is null) return Task.FromResult<EngineEditResult?>(null);
        return OnUiAsync(async () => await _engineDialog.EditAsync(_owner, existing, editKey, editConfig).ConfigureAwait(true));
    }

    private static Control BuildConfirmationBody(string title, string description)
    {
        if (TrySplitLaunchDescription(description, out var command, out var vram))
            return BuildLaunchConfirmation(command, vram);

        // 端口冲突是启动前的风险提示，用 Alert 把结论和正文放在同一层级。
        if (string.Equals(title, "端口被占用", StringComparison.Ordinal))
        {
            return new Alert
            {
                Tone = AlertTone.Warning,
                Title = "端口冲突",
                Content = description,
                IsOpen = true,
            };
        }

        var text = new TextBlock
        {
            Text = description,
            TextWrapping = TextWrapping.Wrap,
        };
        text.Classes.Add("body");
        return text;
    }

    private static Control BuildLaunchConfirmation(string command, string vram)
    {
        var body = new StackPanel { Spacing = 10 };
        var commandBox = new Textarea
        {
            Label = "启动命令",
            Text = command,
            AcceptsReturn = true,
            IsReadOnly = true,
            IsResizable = false,
            FrameHeight = 96,
            TextWrapping = TextWrapping.Wrap,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(commandBox, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(commandBox, ScrollBarVisibility.Auto);
        body.Children.Add(commandBox);

        if (!string.IsNullOrWhiteSpace(vram))
        {
            body.Children.Add(new Alert
            {
                Tone = vram.Contains("可能不足", StringComparison.Ordinal)
                    ? AlertTone.Warning
                    : AlertTone.Success,
                Title = "显存预检",
                Content = vram,
                IsOpen = true,
            });
        }
        return body;
    }

    private static bool TrySplitLaunchDescription(string description, out string command,
        out string vram)
    {
        const string prefix = "将执行:\n";
        if (!description.StartsWith(prefix, StringComparison.Ordinal))
        {
            command = string.Empty;
            vram = string.Empty;
            return false;
        }

        var rest = description[prefix.Length..];
        var separator = rest.IndexOf("\n\n", StringComparison.Ordinal);
        if (separator < 0)
        {
            command = rest;
            vram = string.Empty;
            return true;
        }

        command = rest[..separator];
        vram = rest[(separator + 2)..];
        return true;
    }
}
