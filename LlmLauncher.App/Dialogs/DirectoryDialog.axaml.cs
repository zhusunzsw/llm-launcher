using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using TKCode.Arc;

namespace LlmLauncher.Dialogs;

/// <summary>打开「目录设置」时主窗给出的现状：三个生效路径 + 哪些来自运行覆盖。</summary>
public sealed record DirectoryEditRequest(
    string EngineDir,
    string ModelDir,
    string TemplateDir,
    bool EngineOverridden,
    bool ModelOverridden,
    bool TemplateOverridden);

/// <summary>应用的三个目录；<paramref name="ResetOverrides"/> 为 true 表示删掉「目录」覆盖、回到 config.json。</summary>
public sealed record DirectoryEditResult(
    string EngineDir,
    string ModelDir,
    string TemplateDir,
    bool ResetOverrides);

/// <summary>目录设置：三行路径各带浏览/打开，保存前逐个校验存在性（内联提示，不另弹窗）。</summary>
public sealed partial class DirectoryDialog : UserControl
{
    private TaskCompletionSource<DirectoryEditResult?>? _pending;
    private DirectoryEditResult? _result;
    private string _engineOrigin = string.Empty;
    private string _modelOrigin = string.Empty;
    private string _templateOrigin = string.Empty;

    public DirectoryDialog() => InitializeComponent();

    /// <summary>打开对话框；应用 → 三个路径，恢复配置值 → ResetOverrides，取消 / Esc / 遮罩 → null。</summary>
    public async Task<DirectoryEditResult?> EditAsync(Visual owner, DirectoryEditRequest request)
    {
        _ = owner;   // Dialog 常驻 owner 的视觉树；owner 只用于保留模态入口语义
        Dlg.Title = "目录设置";
        _engineOrigin = request.EngineDir;
        _modelOrigin = request.ModelDir;
        _templateOrigin = request.TemplateDir;
        EngineBox.Text = request.EngineDir;
        ModelBox.Text = request.ModelDir;
        TemplateBox.Text = request.TemplateDir;
        OverrideHint.Text = BuildHint(request);
        ClearValidation();
        _result = null;
        _pending = new TaskCompletionSource<DirectoryEditResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dlg.IsOpen = true;
        return await _pending.Task.ConfigureAwait(true);
    }

    private static string BuildHint(DirectoryEditRequest request)
    {
        var overridden = new System.Collections.Generic.List<string>();
        if (request.EngineOverridden) overridden.Add("引擎目录");
        if (request.ModelOverridden) overridden.Add("模型目录");
        if (request.TemplateOverridden) overridden.Add("模板目录");
        var head = overridden.Count == 0
            ? "三项当前都取自 config.json；只有改动过的项才会写进运行覆盖。"
            : "覆盖中的项：" + string.Join("、", overridden)
              + "。点「恢复配置值」删除覆盖，全部回到 config.json。";
        return head + " 模板目录可留空，表示沿用 config.json。";
    }

    private void OnPathTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (ValidationAlert.IsOpen) ClearValidation();
    }

    private async void OnBrowseEngine(object? sender, RoutedEventArgs e) =>
        await BrowseAsync(EngineBox).ConfigureAwait(true);

    private async void OnBrowseModel(object? sender, RoutedEventArgs e) =>
        await BrowseAsync(ModelBox).ConfigureAwait(true);

    private async void OnBrowseTemplate(object? sender, RoutedEventArgs e) =>
        await BrowseAsync(TemplateBox).ConfigureAwait(true);

    private void OnOpenEngine(object? sender, RoutedEventArgs e) => OpenPath(EngineBox);

    private void OnOpenModel(object? sender, RoutedEventArgs e) => OpenPath(ModelBox);

    private void OnOpenTemplate(object? sender, RoutedEventArgs e) => OpenPath(TemplateBox);

    private async Task BrowseAsync(Input box)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null) return;

        var folders = await top.StorageProvider
            .OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "选择目录",
                AllowMultiple = false,
            })
            .ConfigureAwait(true);

        if (folders.Count == 0) return;
        var path = folders[0].TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path)) return;
        box.Text = path;
        ClearValidation();
    }

    private void OpenPath(Input box)
    {
        var path = box.Text?.Trim() ?? string.Empty;
        if (path.Length == 0 || !Directory.Exists(path))
        {
            ShowValidation($"目录不存在，无法打开：{(path.Length == 0 ? "（空）" : path)}");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            ShowValidation("打开失败：" + ex.Message);
        }
    }

    private void OnDialogClosing(object? sender, OverlayClosingEventArgs e)
    {
        if (e.Result is not string result) return;

        if (result == "reset")
        {
            _result = new DirectoryEditResult(string.Empty, string.Empty, string.Empty, ResetOverrides: true);
            return;
        }

        if (result != "save") return;

        var engine = EngineBox.Text?.Trim() ?? string.Empty;
        var model = ModelBox.Text?.Trim() ?? string.Empty;
        var template = TemplateBox.Text?.Trim() ?? string.Empty;
        // 只校验改动过的项：config.json 里本来就不存在的路径不该拦住别的改动。
        var invalid = new System.Collections.Generic.List<string>();
        if (!SamePath(engine, _engineOrigin) && (engine.Length == 0 || !Directory.Exists(engine)))
            invalid.Add("引擎目录");
        if (!SamePath(model, _modelOrigin) && (model.Length == 0 || !Directory.Exists(model)))
            invalid.Add("模型目录");
        // 模板目录可选：留空 = 沿用 config.json。
        if (!SamePath(template, _templateOrigin) && template.Length > 0 && !Directory.Exists(template))
            invalid.Add("模板目录");
        if (invalid.Count > 0)
        {
            e.Cancel = true;
            ShowValidation(string.Join("、", invalid) + " 不可用（目录不存在，或为空且不能为空），请修正后再应用。");
            return;
        }

        _result = new DirectoryEditResult(engine, model, template, ResetOverrides: false);
    }

    private void OnDialogClosed(object? sender, OverlayClosedEventArgs e)
    {
        Dlg.IsOpen = false;
        var pending = _pending;
        _pending = null;
        pending?.TrySetResult(_result);
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private void ShowValidation(string message)
    {
        ValidationAlert.Content = message;
        ValidationAlert.IsOpen = true;
        EngineBox.IsInvalid = false;
        ModelBox.IsInvalid = false;
        TemplateBox.IsInvalid = false;
    }

    private void ClearValidation() => ValidationAlert.IsOpen = false;
}
