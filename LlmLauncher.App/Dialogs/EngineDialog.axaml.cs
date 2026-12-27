using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using TKCode.Arc;
using LlmLauncher.Core;

namespace LlmLauncher.Dialogs;

/// <summary>UI「添加引擎」的结果：配置键与完整条目，由 MainViewModel 写入唯一 config.json。</summary>
public sealed record EngineEditResult(string Key, EngineConfig Engine);

/// <summary>添加引擎：手动指定 exe/转发壳后跑 --help / 空跑探针，初值带依据，人工改过的字段锁定。</summary>
public sealed partial class EngineDialog : UserControl
{
    private TaskCompletionSource<EngineEditResult?>? _pending;
    private EngineEditResult? _result;
    private IReadOnlyDictionary<string, EngineConfig> _existing = new Dictionary<string, EngineConfig>();
    private readonly HashSet<string> _locked = new(StringComparer.Ordinal);
    private bool _applying;

    public EngineDialog() => InitializeComponent();

    public async Task<EngineEditResult?> EditAsync(Visual owner, IReadOnlyDictionary<string, EngineConfig> existing)
    {
        _ = owner;
        _existing = existing;
        _locked.Clear();
        _applying = true;
        ExeBox.Text = string.Empty;
        DisplayBox.Text = string.Empty;
        FormatBox.Text = string.Empty;
        ModelArgBox.Text = string.Empty;
        VersionBox.Text = string.Empty;
        LogFamilyBox.Text = string.Empty;
        MetricsBox.Text = string.Empty;
        WebUiBox.Text = string.Empty;
        ExtraFlagsBox.Text = string.Empty;
        PathFlagsBox.Text = string.Empty;
        DefaultArgsBox.Text = string.Empty;
        StreamCheck.IsChecked = null;
        _applying = false;
        ConfirmConflict.IsChecked = false;
        StatusAlert.IsOpen = false;
        ConflictAlert.IsOpen = false;
        ConfirmConflict.IsVisible = false;
        EvidenceText.IsVisible = false;
        RawBox.IsVisible = false;
        RawBox.Text = string.Empty;
        UpdateKeyHint();
        _result = null;
        _pending = new TaskCompletionSource<EngineEditResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dlg.Title = "添加引擎";
        Dlg.IsOpen = true;
        return await _pending.Task.ConfigureAwait(true);
    }

    private void OnExeChanged(object? sender, TextChangedEventArgs e)
    {
        UpdateKeyHint();
        UpdateConflict();
    }

    private void UpdateKeyHint()
    {
        var exe = ExeBox.Text?.Trim() ?? string.Empty;
        var key = exe.Length == 0 ? "（待指定 exe路径）" : UniqueKey(exe);
        KeyHint.Text = "配置键：" + key + " · 写入唯一 config.json 的「引擎」节点";
    }

    private static string SanitizeKey(string exePath)
    {
        var stem = Path.GetFileNameWithoutExtension(exePath) ?? string.Empty;
        var chars = stem.Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_').ToArray();
        var key = new string(chars).Trim('_');
        return key.Length == 0 ? "custom_engine" : key;
    }

    private string UniqueKey(string exePath)
    {
        var baseKey = SanitizeKey(exePath);
        if (!_existing.ContainsKey(baseKey)) return baseKey;
        for (var i = 2; i < 1000; i++)
            if (!_existing.ContainsKey(baseKey + "_" + i)) return baseKey + "_" + i;
        return baseKey + "_" + Guid.NewGuid().ToString("N")[..6];
    }

    private async void OnBrowseExe(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择引擎 exe 或转发壳",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("引擎可执行文件") { Patterns = new[] { "*.exe", "*.bat", "*.cmd" } },
            },
        }).ConfigureAwait(true);
        if (files.Count == 0) return;
        var path = files[0].TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path)) ExeBox.Text = path;
    }

    private async void OnProbe(object? sender, RoutedEventArgs e)
    {
        var exe = ExeBox.Text?.Trim() ?? string.Empty;
        if (exe.Length == 0 || !File.Exists(exe))
        {
            ShowStatus(AlertTone.Danger, "无法探测", "exe路径不存在或为空，请选择 .exe 或 .bat/.cmd 转发壳。");
            return;
        }

        ProbeButton.IsEnabled = false;
        try
        {
            var result = await EngineProbe.ProbeAsync(exe).ConfigureAwait(true);
            RawBox.Text = result.RawOutput;
            RawBox.IsVisible = result.RawOutput.Length > 0;
            if (!result.Success || result.Suggestion is null)
            {
                EvidenceText.IsVisible = false;
                ShowStatus(AlertTone.Danger, "探针失败 · 未生成条目",
                    (result.Error ?? "探针失败") + "\n请按 docs/reference/import-engine.md 手工填写。");
                return;
            }

            var s = result.Suggestion;
            ApplySuggestion(FormatBox, s.ModelFormat);
            ApplySuggestion(ModelArgBox, s.ModelArgFlag);
            ApplySuggestion(LogFamilyBox, s.LogFamily);
            ApplySuggestion(MetricsBox, s.MetricsMode);
            ApplySuggestion(WebUiBox, s.WebUiPath);
            if (!_locked.Contains(nameof(StreamCheck)) && s.SupportsStreamUsage is { } stream)
                StreamCheck.IsChecked = stream;
            if (!_locked.Contains(nameof(DisplayBox)) && string.IsNullOrWhiteSpace(DisplayBox.Text))
                DisplayBox.Text = Path.GetFileNameWithoutExtension(exe);

            EvidenceText.Text = "探针（" + s.ProbeCommand + "）依据：\n" +
                                (s.Evidence.Length > 0 ? s.Evidence : "（未找到逐条依据，请人工确认）");
            EvidenceText.IsVisible = true;
            ShowStatus(AlertTone.Success, "探针给出初值",
                "以下字段已按探针依据填入并带锁定保护；显示名、模型格式冲突、默认参数（含 --host/--port）、引擎版本与额外 flags 仍需人工确认。");
            UpdateKeyHint();
            UpdateConflict();
        }
        finally
        {
            ProbeButton.IsEnabled = true;
        }
    }

    private void ApplySuggestion(Input box, string? value)
    {
        if (_locked.Contains(box.Name ?? string.Empty)) return;
        _applying = true;
        try { box.Text = value ?? string.Empty; }
        finally { _applying = false; }
    }

    private void OnSuggestionChanged(object? sender, TextChangedEventArgs e)
    {
        if (_applying || sender is not Input box || string.IsNullOrEmpty(box.Name)) return;
        _locked.Add(box.Name);
        if (box.Name == nameof(FormatBox)) UpdateConflict();
    }

    private void ShowStatus(AlertTone tone, string title, string content)
    {
        StatusAlert.Tone = tone;
        StatusAlert.Title = title;
        StatusAlert.Content = content;
        StatusAlert.IsOpen = true;
    }

    private void UpdateConflict()
    {
        var format = FormatBox.Text?.Trim().TrimStart('.') ?? string.Empty;
        var conflict = format.Length > 0 && _existing.Values.Any(e =>
            string.Equals(e.ModelFormat.Trim().TrimStart('.'), format, StringComparison.OrdinalIgnoreCase));
        ConflictAlert.Content = conflict
            ? $"模型格式「{format}」与已有引擎相同，会互相扫到对方的模型。除非确认共用同一模型目录，请改用一个新格式名。"
            : string.Empty;
        ConflictAlert.IsOpen = conflict;
        ConfirmConflict.IsVisible = conflict;
        if (!conflict) ConfirmConflict.IsChecked = false;
    }

    private void OnDialogClosing(object? sender, OverlayClosingEventArgs e)
    {
        if (e.Result is not string result || result != "save") return;

        var exe = ExeBox.Text?.Trim() ?? string.Empty;
        var display = DisplayBox.Text?.Trim() ?? string.Empty;
        var format = FormatBox.Text?.Trim().TrimStart('.') ?? string.Empty;
        var problems = new List<string>();
        if (exe.Length == 0 || !File.Exists(exe)) problems.Add("exe路径不存在");
        if (display.Length == 0) problems.Add("显示名未填");
        if (format.Length == 0 || format.Any(char.IsWhiteSpace)) problems.Add("模型格式须为无空格扩展名");
        if (ConflictAlert.IsOpen && ConfirmConflict.IsChecked != true)
            problems.Add("模型格式与已有引擎冲突，请改格式名或勾选确认");
        if (problems.Count > 0)
        {
            e.Cancel = true;
            ShowStatus(AlertTone.Danger, "无法保存", string.Join("；", problems) + "。");
            return;
        }

        var key = UniqueKey(exe);
        var modelArg = ModelArgBox.Text?.Trim() ?? string.Empty;
        var mode = modelArg.Equals("--config", StringComparison.OrdinalIgnoreCase)
            ? "config"
            : modelArg.Length == 0 ? "positional" : "flag";
        var defaults = (DefaultArgsBox.Text ?? string.Empty)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        _result = new EngineEditResult(key, new EngineConfig
        {
            Display = display,
            ModelFormat = format,
            ExeName = Path.GetFileName(exe),
            ExePath = exe,
            ModelArgFlag = modelArg,
            ModelParameterMode = mode,
            DefaultArgs = defaults,
            LogFamily = LogFamilyBox.Text?.Trim() ?? string.Empty,
            MetricsMode = MetricsBox.Text?.Trim() ?? string.Empty,
            WebUiPath = string.IsNullOrWhiteSpace(WebUiBox.Text) ? "/" : WebUiBox.Text.Trim(),
            SupportsStreamUsage = StreamCheck.IsChecked,
            VersionTag = VersionBox.Text?.Trim() ?? string.Empty,
            ExtraModelFlags = SplitFlags(ExtraFlagsBox.Text),
            ExtraPathValueFlags = SplitFlags(PathFlagsBox.Text),
        });
    }

    private static List<string> SplitFlags(string? text) =>
        (text ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private void OnDialogClosed(object? sender, OverlayClosedEventArgs e)
    {
        Dlg.IsOpen = false;
        var pending = _pending;
        _pending = null;
        pending?.TrySetResult(_result);
    }
}