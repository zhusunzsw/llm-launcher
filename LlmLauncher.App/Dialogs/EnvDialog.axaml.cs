using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using TKCode.Arc;

namespace LlmLauncher.Dialogs;

/// <summary>模型环境变量编辑器。解析规则逐字移植旧 EnvDialog.cs:Parse；
/// 格式错误在对话框内联提示并保持打开（不再另弹一个 MessageBox）。</summary>
public sealed partial class EnvDialog : UserControl
{
    private TaskCompletionSource<Dictionary<string, string>?>? _pending;
    private bool _saveRequested;

    public EnvDialog() => InitializeComponent();

    /// <summary>解析「变量名=值」行（后行覆盖同行名）；出现没有「=」或变量名为空的行 → 整体返回 null。</summary>
    internal static Dictionary<string, string>? Parse(string text)
    {
        var res = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            if (line.StartsWith("set ", StringComparison.OrdinalIgnoreCase)) line = line[4..].Trim();
            var eq = line.IndexOf('=');
            if (eq <= 0) return null;
            res[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        return res;
    }

    /// <summary>打开编辑器；保存 → 解析结果，取消 / Esc / 遮罩 → null。</summary>
    public async Task<Dictionary<string, string>?> EditAsync(Visual owner, string modelDisplay,
        IEnumerable<KeyValuePair<string, string>> current)
    {
        _ = owner;   // Dialog 常驻 owner 的视觉树；owner 只用于保留模态入口语义
        Dlg.Title = "环境变量 — " + modelDisplay;
        EnvBox.Text = string.Join(Environment.NewLine,
            current.Where(kv => !string.IsNullOrWhiteSpace(kv.Key))
                   .Select(kv => kv.Key + "=" + kv.Value));
        ClearValidation();
        _saveRequested = false;
        _pending = new TaskCompletionSource<Dictionary<string, string>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dlg.IsOpen = true;
        return await _pending.Task.ConfigureAwait(true);
    }

    private void OnEnvTextChanged(object? sender, TextChangedEventArgs e)
    {
        // 用户修正后收起内联错误；未修正时保留，避免错误提示一闪而过。
        if (ValidationAlert.IsOpen && Parse(EnvBox.Text ?? string.Empty) is not null)
            ClearValidation();
    }

    private void OnDialogClosing(object? sender, OverlayClosingEventArgs e)
    {
        // arc:Dialog.Result 按钮会触发关闭；坏行时 Cancel 让对话框保持打开（内联错误已显示）。
        if (e.Result is string result && result == "save" && Parse(EnvBox.Text ?? string.Empty) is null)
        {
            e.Cancel = true;
            ValidationAlert.IsOpen = true;
            EnvBox.IsInvalid = true;
            return;
        }
        _saveRequested = e.Result is string r && r == "save";
    }

    private void OnDialogClosed(object? sender, OverlayClosedEventArgs e)
    {
        Dlg.IsOpen = false;
        var pending = _pending;
        _pending = null;
        if (pending is null) return;
        if (!_saveRequested) { pending.TrySetResult(null); return; }
        pending.TrySetResult(Parse(EnvBox.Text ?? string.Empty));
    }

    private void ClearValidation()
    {
        ValidationAlert.IsOpen = false;
        EnvBox.IsInvalid = false;
    }
}
