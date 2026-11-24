using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using TKCode.Arc;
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
    Task<object?> ShowAsync(string title, object content, string description, params DialogAction[] actions);
    void Toast(string title, string description, ToastKind kind = ToastKind.Info);
    Task<CloseChoice> ShowCloseAsync();
    void RegisterEnvironmentDialog(EnvDialog dialog);
    Task<Dictionary<string, string>?> EditEnvironmentAsync(string modelDisplay,
        IEnumerable<KeyValuePair<string, string>> current);
}

/// <summary>把 Arc 的 Dialog.ConfirmAsync / Dialog.ShowAsync / Toast.Show 收在一处，
/// owner 由主窗在 Initialize 时注入 —— VM 只依赖 <see cref="IDialogService"/>，不再直接引用 Arc 弹窗 API。</summary>
public sealed class DialogService : IDialogService
{
    private Visual? _owner;
    private EnvDialog? _envDialog;

    public void Attach(Visual owner) => _owner = owner;

    public void RegisterEnvironmentDialog(EnvDialog dialog) => _envDialog = dialog;

    public async Task<bool> ConfirmAsync(string title, string description, string confirmText, string cancelText,
        bool isDanger = false)
    {
        if (_owner is null) return false;
        return await Dialog.ConfirmAsync(_owner, title, description, confirmText, cancelText, isDanger)
            .ConfigureAwait(true);
    }

    public async Task<object?> ShowAsync(string title, object content, string description,
        params DialogAction[] actions)
    {
        if (_owner is null) return null;
        return await Dialog.ShowAsync(_owner, title, content, description, actions).ConfigureAwait(true);
    }

    public void Toast(string title, string description, ToastKind kind = ToastKind.Info)
    {
        if (_owner is null) return;
        try { TKCode.Arc.Toast.Show(_owner, title, kind, description, null, TimeSpan.FromSeconds(5), null); }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    /// <summary>关窗三按钮。Esc / 遮罩 / 关闭按钮都返回 null —— 与「取消」同一分支。</summary>
    public async Task<CloseChoice> ShowCloseAsync()
    {
        var result = await ShowAsync("本地大模型启动器", "关闭窗口", "缩小到托盘（引擎继续运行），还是退出程序？",
            new DialogAction("最小化", "minimize", ButtonVariant.Secondary),
            new DialogAction("退出", "exit", ButtonVariant.Primary),
            new DialogAction("取消", "cancel", ButtonVariant.Ghost));
        return result switch
        {
            "minimize" => CloseChoice.Minimize,
            "exit" => CloseChoice.Exit,
            _ => CloseChoice.Cancel,
        };
    }

    public async Task<Dictionary<string, string>?> EditEnvironmentAsync(string modelDisplay,
        IEnumerable<KeyValuePair<string, string>> current)
    {
        if (_envDialog is null || _owner is null) return null;
        return await _envDialog.EditAsync(_owner, modelDisplay, current).ConfigureAwait(true);
    }
}
