using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using TKCode.Arc;
using LlmLauncher.Core;

namespace LlmLauncher.Dialogs;

/// <summary>UI「添加引擎」的结果：配置键与完整条目，由 MainViewModel 写入唯一 config.json。</summary>
public sealed record EngineEditResult(string Key, EngineConfig Engine);

/// <summary>「默认参数」Tab 的一行 token；直接编辑文本并通知父对话框刷新摘要与端点校验。</summary>
public sealed class EngineTokenLine : INotifyPropertyChanged
{
    private readonly Action? _changed;
    private string _text;

    public EngineTokenLine(string text, Action? changed = null)
    {
        _text = text ?? string.Empty;
        _changed = changed;
    }

    public string Text
    {
        get => _text;
        set
        {
            var next = value ?? string.Empty;
            if (string.Equals(_text, next, StringComparison.Ordinal)) return;
            _text = next;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
            _changed?.Invoke();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>添加引擎：手动指定 exe/转发壳后跑 --help / 空跑探针，初值带依据，人工改过的字段锁定。</summary>
public sealed partial class EngineDialog : UserControl
{
    private const int BasicTabIndex = 0;
    private const int ProtocolTabIndex = 1;
    private const int DefaultArgsTabIndex = 2;

    private TaskCompletionSource<EngineEditResult?>? _pending;
    private EngineEditResult? _result;
    private IReadOnlyDictionary<string, EngineConfig> _existing = new Dictionary<string, EngineConfig>();
    private readonly HashSet<string> _locked = new(StringComparer.Ordinal);
    private readonly ObservableCollection<EngineTokenLine> _tokenLines = new();
    private IReadOnlyList<string> _editDefaults = Array.Empty<string>();
    private bool _applying;
    private string _presetAuxPrefix = string.Empty;
    private string? _editingKey;
    private int _validationFocusTab = -1;
    private Control? _validationFocusControl;

    private sealed record EnginePreset(
        string Display, string DisplayName, string Format, string ExeName, string ModelArg, string Mode,
        string LogFamily, string Metrics, bool? StreamUsage, string WebUiPath, string AuxPrefix,
        string[] Defaults);

    // 四类引擎家族模板（用户决策 Q5=B）：只预填本机引擎约定，不下载、不联网、不引用外部链接。
    private static readonly EnginePreset[] Presets =
    {
        new("llama.cpp CUDA", "llama.cpp CUDA", "gguf", "llama-server.exe", "-m", "flag",
            "llama", "prometheus", true, "/", "mmproj-",
            new[] { "--host", "127.0.0.1", "--port", "8093", "--metrics", "-ngl", "99", "-fa", "on", "-np", "1", "-c", "16384" }),
        new("llama.cpp CPU", "llama.cpp CPU", "gguf", "llama-server.exe", "-m", "flag",
            "llama", "prometheus", true, "/", "mmproj-",
            new[] { "--host", "127.0.0.1", "--port", "8094", "--metrics", "-ngl", "0", "-np", "1", "-c", "16384" }),
        new("NInfer", "NInfer", "ninfer", "ninfer-serve.exe", "", "positional",
            "ninfer", "none", false, "/", "",
            new[] { "--host", "127.0.0.1", "--port", "8090" }),
        new("Strata", "Strata", "strata", "run-strata.bat", "--config", "config",
            "strata", "strata", true, "/", "",
            new[] { "--engine", "strata", "--host", "127.0.0.1", "--port", "8091" }),
        new("Basalt", "Basalt", "basalt", "run-basalt.bat", "", "positional",
            "basalt", "basalt", true, "/", "",
            new[] { "--host", "127.0.0.1", "--port", "8092", "--gpu", "0", "--kv", "int8", "--max-context", "16384", "--max-running", "1" }),
    };

    public EngineDialog()
    {
        InitializeComponent();
        PresetBox.ItemsSource = Presets.Select(p => p.Display).Concat(new[] { "自定义（不使用模板）" }).ToArray();
        TokenItems.ItemsSource = _tokenLines;
    }

    public async Task<EngineEditResult?> EditAsync(Visual owner, IReadOnlyDictionary<string, EngineConfig> existing,
                                                   string? editKey = null, EngineConfig? editConfig = null)
    {
        _ = owner;
        _existing = existing;
        _editingKey = editKey;
        _locked.Clear();
        _presetAuxPrefix = string.Empty;
        _applying = true;
        PresetBox.SelectedIndex = -1;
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
        StreamCheck.IsChecked = null;
        _editDefaults = editConfig?.DefaultArgs?.ToList() ?? new List<string>();
        if (editConfig is not null)
        {
            ExeBox.Text = editConfig.ExePath;
            DisplayBox.Text = editConfig.Display;
            FormatBox.Text = editConfig.ModelFormat;
            ModelArgBox.Text = editConfig.ModelArgFlag;
            VersionBox.Text = editConfig.VersionTag;
            LogFamilyBox.Text = editConfig.LogFamily;
            MetricsBox.Text = editConfig.MetricsMode;
            WebUiBox.Text = editConfig.WebUiPath;
            ExtraFlagsBox.Text = string.Join(",", editConfig.ExtraModelFlags);
            PathFlagsBox.Text = string.Join(",", editConfig.ExtraPathValueFlags);
            StreamCheck.IsChecked = editConfig.SupportsStreamUsage;
            _presetAuxPrefix = editConfig.AuxModelPrefix;
        }
        SetDefaultArgs(editConfig?.DefaultArgs ?? (IEnumerable<string>)Array.Empty<string>());
        _applying = false;
        ConfirmConflict.IsChecked = false;
        ConfirmNoEndpoint.IsChecked = false;
        StatusAlert.IsOpen = false;
        EndpointAlert.IsOpen = false;
        ConfirmNoEndpoint.IsVisible = false;
        ConflictAlert.IsOpen = false;
        ConfirmConflict.IsVisible = false;
        EvidenceText.IsVisible = false;
        RawBox.IsVisible = false;
        RawBox.Text = string.Empty;
        ClearInvalidMarks();
        FormTabs.SelectedIndex = BasicTabIndex;
        UpdateDescription();
        UpdateConflict();
        UpdateEndpointWarning();
        UpdateDefaultArgsSummary();
        _result = null;
        _pending = new TaskCompletionSource<EngineEditResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dlg.Title = editKey is null ? "添加引擎" : "编辑引擎";
        Dlg.IsOpen = true;
        if (Dlg.Surface is { } surface)
        {
            surface.MaxWidth = 900;
            var viewportH = TopLevel.GetTopLevel(this)?.ClientSize.Height ?? 800;
            var surfaceMaxH = Math.Max(360, Math.Min(760, viewportH - 48));
            surface.MaxHeight = surfaceMaxH;
            // arc:Tabs 的内容宿主不会压缩子项高度；这里给每个 Tab 的滚动区一个与视口匹配的高度上限，
            // 保证 footer 始终可见、内容过多时在本 Tab 内滚动。
            var scrollMaxH = Math.Max(120, surfaceMaxH - 420);
            BasicScroll.MaxHeight = scrollMaxH;
            ProtocolScroll.MaxHeight = scrollMaxH;
            DefaultArgsScroll.MaxHeight = scrollMaxH;
        }
        return await _pending.Task.ConfigureAwait(true);
    }

    private void OnExeChanged(object? sender, TextChangedEventArgs e)
    {
        ExeBox.IsInvalid = false;
        UpdateDescription();
        UpdateConflict();
    }

    private void OnFieldEdited(object? sender, TextChangedEventArgs e)
    {
        if (sender is Input box) box.IsInvalid = false;
    }

    private void UpdateDescription()
    {
        var exe = ExeBox.Text?.Trim() ?? string.Empty;
        var key = exe.Length == 0 ? "（待指定 exe路径）" : UniqueKey(exe);
        Dlg.Description = "配置键：" + key;
    }

    private void OnPresetChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_applying) return;
        var index = PresetBox.SelectedIndex;
        if (index < 0) return;
        _applying = true;
        try
        {
            var preset = index < Presets.Length ? Presets[index] : null;
            _locked.Clear();
            _presetAuxPrefix = preset?.AuxPrefix ?? string.Empty;
            DisplayBox.Text = preset?.DisplayName ?? string.Empty;
            FormatBox.Text = preset?.Format ?? string.Empty;
            ModelArgBox.Text = preset?.ModelArg ?? string.Empty;
            LogFamilyBox.Text = preset?.LogFamily ?? string.Empty;
            MetricsBox.Text = preset?.Metrics ?? string.Empty;
            WebUiBox.Text = preset?.WebUiPath ?? "/";
            StreamCheck.IsChecked = preset?.StreamUsage;
            SetDefaultArgs(preset?.Defaults ?? (IEnumerable<string>)Array.Empty<string>());
            ExtraFlagsBox.Text = string.Empty;
            PathFlagsBox.Text = string.Empty;
            VersionBox.Text = string.Empty;
        }
        finally
        {
            _applying = false;
        }
        UpdateDescription();
        UpdateConflict();
        UpdateEndpointWarning();
        UpdateDefaultArgsSummary();
    }

    // ---------- 默认参数（Tab 3，两列可直接编辑） ----------

    private void SetDefaultArgs(IEnumerable<string> tokens)
    {
        _tokenLines.Clear();
        foreach (var token in tokens) _tokenLines.Add(new EngineTokenLine(token, OnTokenLineEdited));
        UpdateDefaultArgsSummary();
    }

    private void OnTokenLineEdited()
    {
        if (_applying) return;
        UpdateDefaultArgsSummary();
        UpdateEndpointWarning();
    }

    private List<string> ReadDefaultArgs() =>
        _tokenLines.Select(line => (line.Text ?? string.Empty).Trim())
                   .Where(text => text.Length > 0)
                   .ToList();

    private void UpdateDefaultArgsSummary()
    {
        var tokens = ReadDefaultArgs();
        var count = tokens.Count + " 项";
        DefaultArgsCount.Text = count;
        DefaultArgsTabCount.Text = count;
        DefaultArgsSummary.Text = BuildDefaultArgsSummary(tokens);
    }

    private static string BuildDefaultArgsSummary(IReadOnlyList<string> tokens)
    {
        if (tokens.Count == 0) return "（无）";
        var pairs = new List<string>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.StartsWith("--", StringComparison.Ordinal) && i + 1 < tokens.Count && !tokens[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                pairs.Add(token + " " + tokens[i + 1]);
                i++;
            }
            else
            {
                pairs.Add(token);
            }
        }
        var head = string.Join(" · ", pairs.Take(3));
        return pairs.Count > 3 ? head + " …" : head;
    }

    private void OnEditDefaultArgs(object? sender, RoutedEventArgs e)
    {
        FormTabs.SelectedIndex = DefaultArgsTabIndex;
    }

    private void OnRestoreDefaultArgs(object? sender, RoutedEventArgs e)
    {
        var preset = PresetBox.SelectedIndex >= 0 && PresetBox.SelectedIndex < Presets.Length
            ? Presets[PresetBox.SelectedIndex]
            : null;
        _applying = true;
        try
        {
            if (preset is not null) SetDefaultArgs(preset.Defaults);
            else SetDefaultArgs(_editDefaults);
        }
        finally
        {
            _applying = false;
        }
        UpdateDefaultArgsSummary();
        UpdateEndpointWarning();
    }

    private void OnAddTokenLine(object? sender, RoutedEventArgs e)
    {
        _tokenLines.Add(new EngineTokenLine(string.Empty, OnTokenLineEdited));
        UpdateDefaultArgsSummary();
        UpdateEndpointWarning();
    }

    // ---------- 协议校验 ----------

    private void UpdateEndpointWarning()
    {
        var tokens = ReadDefaultArgs();
        var missing = LaunchProbe.FindEndpoint(tokens) is null;
        EndpointAlert.Content = missing
            ? "默认参数缺少有效的 --host / --port：保存后将无法进行网页对话、连接与测速。请补齐，或勾选下方确认仅命令行使用。"
            : string.Empty;
        EndpointAlert.IsOpen = missing;
        ConfirmNoEndpoint.IsVisible = missing;
        if (!missing) ConfirmNoEndpoint.IsChecked = false;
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
        if (_editingKey is not null) return _editingKey;
        var baseKey = SanitizeKey(exePath);
        if (!_existing.TryGetValue(baseKey, out var baseExisting) || baseExisting.Placeholder) return baseKey;
        for (var i = 2; i < 1000; i++)
        {
            var candidate = baseKey + "_" + i;
            if (!_existing.TryGetValue(candidate, out var existing) || existing.Placeholder) return candidate;
        }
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
        EvidenceText.IsVisible = false;
        RawBox.IsVisible = false;
        ShowStatus(AlertTone.Info, "探针", "正在运行探针…");
        try
        {
            var result = await EngineProbe.ProbeAsync(exe).ConfigureAwait(true);
            RawBox.Text = result.RawOutput;
            RawBox.IsVisible = result.RawOutput.Length > 0;
            if (!result.Success || result.Suggestion is null)
            {
                EvidenceText.IsVisible = false;
                ShowStatus(AlertTone.Danger, "探针失败 · 未生成条目",
                    (result.Error ?? "探针失败") + "\n可先选择上方引擎家族模板，再确认 exe 可直接运行、能响应 --help 或空跑；也可手工填写下方字段。");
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
            UpdateDescription();
            UpdateConflict();
            UpdateEndpointWarning();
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
        box.IsInvalid = false;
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
        var conflict = format.Length > 0 && _existing.Any(pair =>
            !string.Equals(pair.Key, _editingKey, StringComparison.OrdinalIgnoreCase) &&
            !pair.Value.Placeholder &&
            string.Equals(pair.Value.ModelFormat.Trim().TrimStart('.'), format, StringComparison.OrdinalIgnoreCase));
        ConflictAlert.Content = conflict
            ? $"模型格式「{format}」与已有引擎相同，会互相扫到对方的模型。除非确认共用同一模型目录，请改用一个新格式名。"
            : string.Empty;
        ConflictAlert.IsOpen = conflict;
        ConfirmConflict.IsVisible = conflict;
        if (!conflict) ConfirmConflict.IsChecked = false;
    }

    private void ClearInvalidMarks()
    {
        ExeBox.IsInvalid = false;
        DisplayBox.IsInvalid = false;
        FormatBox.IsInvalid = false;
        _validationFocusTab = -1;
        _validationFocusControl = null;
    }

    private void MarkInvalid(Input box, int tabIndex)
    {
        box.IsInvalid = true;
        MarkFocus(box, tabIndex);
    }

    private void MarkFocus(Control control, int tabIndex)
    {
        if (_validationFocusTab >= 0) return;
        _validationFocusTab = tabIndex;
        _validationFocusControl = control;
    }

    private void OnDialogClosing(object? sender, OverlayClosingEventArgs e)
    {
        if (e.Result is not string result || result != "save") return;

        ClearInvalidMarks();
        var exe = ExeBox.Text?.Trim() ?? string.Empty;
        var display = DisplayBox.Text?.Trim() ?? string.Empty;
        var format = FormatBox.Text?.Trim().TrimStart('.') ?? string.Empty;
        var defaults = ReadDefaultArgs();
        var problems = new List<string>();
        if (exe.Length == 0 || !File.Exists(exe))
        {
            problems.Add("exe路径不存在");
            MarkInvalid(ExeBox, BasicTabIndex);
        }
        if (display.Length == 0)
        {
            problems.Add("显示名未填");
            MarkInvalid(DisplayBox, BasicTabIndex);
        }
        if (format.Length == 0 || format.Any(char.IsWhiteSpace))
        {
            problems.Add("模型格式须为无空格扩展名");
            MarkInvalid(FormatBox, BasicTabIndex);
        }
        if (LaunchProbe.FindEndpoint(defaults) is null && ConfirmNoEndpoint.IsChecked != true)
        {
            problems.Add("默认参数缺少 --host/--port，请补齐或勾选确认仅命令行使用");
            MarkFocus(ConfirmNoEndpoint, ProtocolTabIndex);
        }
        if (ConflictAlert.IsOpen && ConfirmConflict.IsChecked != true)
        {
            problems.Add("模型格式与已有引擎冲突，请改格式名或勾选确认");
            MarkFocus(ConfirmConflict, ProtocolTabIndex);
        }
        if (problems.Count > 0)
        {
            e.Cancel = true;
            ShowStatus(AlertTone.Danger, "无法保存", string.Join("；", problems) + "。");
            if (_validationFocusTab >= 0)
            {
                FormTabs.SelectedIndex = _validationFocusTab;
                var target = _validationFocusControl;
                if (target is not null)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        target.BringIntoView();
                        target.Focus();
                    });
                }
            }
            return;
        }

        var key = UniqueKey(exe);
        var modelArg = ModelArgBox.Text?.Trim() ?? string.Empty;
        var mode = modelArg.Equals("--config", StringComparison.OrdinalIgnoreCase)
            ? "config"
            : modelArg.Length == 0 ? "positional" : "flag";
        _result = new EngineEditResult(key, new EngineConfig
        {
            Display = display,
            ModelFormat = format,
            ExeName = Path.GetFileName(exe),
            ExePath = exe,
            ModelArgFlag = modelArg,
            ModelParameterMode = mode,
            DefaultArgs = defaults,
            AuxModelPrefix = _presetAuxPrefix,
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
