using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LlmLauncher.Core;
using TKCode.Arc;

namespace LlmLauncher.Dialogs;

/// <summary>
/// 日志设置：三类日志的开关与保留策略。保存返回深拷贝后的配置，取消 / Esc / 遮罩返回 null；
/// 传入的配置不会被修改。
/// </summary>
public sealed partial class LoggingSettingsDialog : UserControl
{
    private const long MiB = 1024L * 1024L;
    private const long MaxCategoryFileMiB = 1024;
    private const long MaxCategoryTotalMiB = 64L * 1024;
    private const int MaxCategoryFiles = 100_000;
    private const int MaxCrashKeepFiles = 10_000;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private TaskCompletionSource<LoggingConfig?>? _pending;
    private string? _stateRoot;
    private LoggingConfig? _current;
    private LoggingConfig? _result;
    private Input? _firstInvalid;

    public LoggingSettingsDialog()
    {
        InitializeComponent();
        Load(new LoggingConfig());
    }

    /// <summary>
    /// 打开日志设置。owner 只用于保留模态入口语义，Dialog 常驻 owner 的视觉树；
    /// 保存 → 包含当前表单值的克隆配置，取消 / Esc / 遮罩 → null。
    /// </summary>
    public async Task<LoggingConfig?> EditAsync(Visual owner, LoggingConfig current, string? stateRoot = null)
    {
        ArgumentNullException.ThrowIfNull(current);
        _ = owner;
        _stateRoot = stateRoot;

        Dlg.Title = "日志设置";
        var snapshot = current.Clone();
        _current = snapshot;
        Load(snapshot);
        ClearValidation();
        _result = null;
        _pending = new TaskCompletionSource<LoggingConfig?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dlg.IsOpen = true;
        if (Dlg.Surface is { } surface)
        {
            // 窄窗收口（#68）：窗口高度不足时把对话框压在视口内，正文滚动、footer 始终可点。
            var viewport = TopLevel.GetTopLevel(this)?.ClientSize ?? new Size(900, 760);
            surface.MaxWidth = 780;
            var surfaceMaxH = Math.Max(360, Math.Min(820, viewport.Height - 48));
            surface.MaxHeight = surfaceMaxH;
            // 内容 ScrollViewer 不随 Surface 收缩，需显式限量，否则会把 footer（取消/恢复默认/保存）顶出视口。
            BodyScroll.MaxHeight = Math.Max(120, surfaceMaxH - 228);
        }
        return await _pending.Task.ConfigureAwait(true);
    }

    private void Load(LoggingConfig current)
    {
        EngineSwitch.IsChecked = current.Engine.Enabled;
        EngineRetentionBox.Text = current.Engine.RetentionDays.ToString(Invariant);
        EngineMaxFilesBox.Text = current.Engine.MaxFiles.ToString(Invariant);
        EngineMaxFileBytesBox.Text = ToMiB(current.Engine.MaxFileBytes);
        EngineMaxTotalBytesBox.Text = ToMiB(current.Engine.MaxTotalBytes);

        SoftwareSwitch.IsChecked = current.Software.Enabled;
        SoftwareRetentionBox.Text = current.Software.RetentionDays.ToString(Invariant);
        SoftwareMaxFilesBox.Text = current.Software.MaxFiles.ToString(Invariant);
        SoftwareMaxFileBytesBox.Text = ToMiB(current.Software.MaxFileBytes);
        SoftwareMaxTotalBytesBox.Text = ToMiB(current.Software.MaxTotalBytes);

        CrashSwitch.IsChecked = current.Crash.Enabled;
        CrashKeepFilesBox.Text = current.Crash.KeepFiles.ToString(Invariant);

        LogFolderBox.Text = current.Folder;
        UpdateCategoryEnabledState();
    }

    private void OnSwitchChanged(object? sender, RoutedEventArgs e)
    {
        UpdateCategoryEnabledState();
        if (ValidationAlert.IsOpen) ClearValidation();
    }

    private void UpdateCategoryEnabledState()
    {
        var engineOn = EngineSwitch.IsChecked == true;
        EngineRetentionBox.IsEnabled = engineOn;
        EngineMaxFilesBox.IsEnabled = engineOn;
        EngineMaxFileBytesBox.IsEnabled = engineOn;
        EngineMaxTotalBytesBox.IsEnabled = engineOn;

        var softwareOn = SoftwareSwitch.IsChecked == true;
        SoftwareRetentionBox.IsEnabled = softwareOn;
        SoftwareMaxFilesBox.IsEnabled = softwareOn;
        SoftwareMaxFileBytesBox.IsEnabled = softwareOn;
        SoftwareMaxTotalBytesBox.IsEnabled = softwareOn;

        CrashKeepFilesBox.IsEnabled = CrashSwitch.IsChecked == true;
    }

    private async void OnBrowseFolder(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is not { } provider) return;
        var folders = await provider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择日志目录",
            AllowMultiple = false,
        });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
            LogFolderBox.Text = path;
    }

    private void OnOpenFolder(object? sender, RoutedEventArgs e)
    {
        var raw = (LogFolderBox.Text ?? string.Empty).Trim();
        var path = ResolveLogFolderPath(raw);
        if (!Directory.Exists(path))
        {
            ValidationAlert.Title = "无法打开日志目录";
            ValidationAlert.Content = "目录不存在：" + path + "。可先创建该目录，或用「浏览…」选择现有目录。";
            ValidationAlert.IsOpen = true;
            LogFolderBox.IsInvalid = true;
            LogFolderBox.Focus();
            return;
        }
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    private string ResolveLogFolderPath(string folder)
    {
        var root = string.IsNullOrWhiteSpace(_stateRoot)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LlmLauncher")
            : _stateRoot;
        if (folder.Length == 0) return Path.Combine(root, "logs");
        return Path.IsPathRooted(folder) ? folder : Path.Combine(root, folder);
    }

    private void OnSettingsTextChanged(object? sender, TextChangedEventArgs e)
    {
        // 用户修正后收起内联错误；未修正时保留，避免错误提示一闪而过。
        if (ValidationAlert.IsOpen) ClearValidation();
    }

    private void OnRestoreDefaults(object? sender, RoutedEventArgs e)
    {
        // LoggingConfig 是默认值的唯一来源，避免 DTO 与对话框各自维护一套数字。
        Load(new LoggingConfig());
        ClearValidation();
    }

    private void OnDialogClosing(object? sender, OverlayClosingEventArgs e)
    {
        if (e.Result is not string result || result != "save") return;

        ClearValidation();
        var errors = new List<string>();
        var source = _current ?? throw new InvalidOperationException("日志设置尚未打开。");

        var folder = (LogFolderBox.Text ?? string.Empty).Trim();
        if (File.Exists(folder))
            errors.Add("日志文件夹路径指向一个文件，请改用目录。");

        var engineOn = EngineSwitch.IsChecked == true;
        var engineRetentionDays = source.Engine.RetentionDays;
        var engineMaxFiles = source.Engine.MaxFiles;
        var engineMaxFileBytes = source.Engine.MaxFileBytes;
        var engineMaxTotalBytes = source.Engine.MaxTotalBytes;
        if (engineOn)
        {
            if (!TryReadInt(EngineRetentionBox, 1, 365, out engineRetentionDays))
                errors.Add("引擎日志保存天数须为 1–365 的整数。");
            if (!TryReadInt(EngineMaxFilesBox, 1, MaxCategoryFiles, out engineMaxFiles))
                errors.Add($"引擎日志最多文件数须为 1–{MaxCategoryFiles} 的整数。");
            if (!TryReadMiB(EngineMaxFileBytesBox, source.Engine.MaxFileBytes, MaxCategoryFileMiB * MiB, out engineMaxFileBytes))
                errors.Add($"引擎日志单文件上限须为大于 0 且不超过 {MaxCategoryFileMiB} MiB 的数值。");
            if (!TryReadMiB(EngineMaxTotalBytesBox, source.Engine.MaxTotalBytes, MaxCategoryTotalMiB * MiB, out engineMaxTotalBytes))
                errors.Add($"引擎日志总容量上限须为大于 0 且不超过 {MaxCategoryTotalMiB} MiB 的数值。");
            if (engineMaxFileBytes > 0 && engineMaxTotalBytes > 0 && engineMaxTotalBytes < engineMaxFileBytes)
            {
                MarkInvalid(EngineMaxTotalBytesBox);
                errors.Add("引擎日志总容量上限不得小于单文件上限。");
            }
        }

        var softwareOn = SoftwareSwitch.IsChecked == true;
        var softwareRetentionDays = source.Software.RetentionDays;
        var softwareMaxFiles = source.Software.MaxFiles;
        var softwareMaxFileBytes = source.Software.MaxFileBytes;
        var softwareMaxTotalBytes = source.Software.MaxTotalBytes;
        if (softwareOn)
        {
            if (!TryReadInt(SoftwareRetentionBox, 1, 365, out softwareRetentionDays))
                errors.Add("软件日志保存天数须为 1–365 的整数。");
            if (!TryReadInt(SoftwareMaxFilesBox, 1, MaxCategoryFiles, out softwareMaxFiles))
                errors.Add($"软件日志最多文件数须为 1–{MaxCategoryFiles} 的整数。");
            if (!TryReadMiB(SoftwareMaxFileBytesBox, source.Software.MaxFileBytes, MaxCategoryFileMiB * MiB, out softwareMaxFileBytes))
                errors.Add($"软件日志单文件上限须为大于 0 且不超过 {MaxCategoryFileMiB} MiB 的数值。");
            if (!TryReadMiB(SoftwareMaxTotalBytesBox, source.Software.MaxTotalBytes, MaxCategoryTotalMiB * MiB, out softwareMaxTotalBytes))
                errors.Add($"软件日志总容量上限须为大于 0 且不超过 {MaxCategoryTotalMiB} MiB 的数值。");
            if (softwareMaxFileBytes > 0 && softwareMaxTotalBytes > 0 && softwareMaxTotalBytes < softwareMaxFileBytes)
            {
                MarkInvalid(SoftwareMaxTotalBytesBox);
                errors.Add("软件日志总容量上限不得小于单文件上限。");
            }
        }

        var crashOn = CrashSwitch.IsChecked == true;
        var crashKeepFiles = source.Crash.KeepFiles;
        if (crashOn)
        {
            if (!TryReadInt(CrashKeepFilesBox, 1, MaxCrashKeepFiles, out crashKeepFiles))
                errors.Add($"崩溃日志保留份数须为 1–{MaxCrashKeepFiles} 的整数。");
        }

        if (errors.Count > 0)
        {
            e.Cancel = true;
            ValidationAlert.Title = "无法保存";
            ValidationAlert.Content = string.Join(" ", errors);
            ValidationAlert.IsOpen = true;
            _firstInvalid?.Focus();
            return;
        }

        // 先深拷贝，再只改副本；调用方持有的配置与三个子配置均保持不变。
        var clone = source.Clone();
        clone.Engine.Enabled = engineOn;
        clone.Engine.RetentionDays = engineRetentionDays;
        clone.Engine.MaxFileBytes = engineMaxFileBytes;
        clone.Engine.MaxTotalBytes = engineMaxTotalBytes;
        clone.Engine.MaxFiles = engineMaxFiles;
        clone.Software.Enabled = softwareOn;
        clone.Software.RetentionDays = softwareRetentionDays;
        clone.Software.MaxFileBytes = softwareMaxFileBytes;
        clone.Software.MaxTotalBytes = softwareMaxTotalBytes;
        clone.Software.MaxFiles = softwareMaxFiles;
        clone.Crash.Enabled = crashOn;
        clone.Crash.KeepFiles = crashKeepFiles;
        clone.Folder = folder;
        _result = clone;
    }

    private void OnDialogClosed(object? sender, OverlayClosedEventArgs e)
    {
        Dlg.IsOpen = false;
        var pending = _pending;
        _pending = null;
        _current = null;
        pending?.TrySetResult(_result);
    }

    private bool TryReadInt(Input input, int min, int max, out int value)
    {
        var text = (input.Text ?? string.Empty).Trim();
        if (int.TryParse(text, NumberStyles.None, Invariant, out value) && value >= min && value <= max)
            return true;
        value = 0;
        MarkInvalid(input);
        return false;
    }

    private bool TryReadMiB(Input input, long originalBytes, long maxBytes, out long bytes)
    {
        var text = (input.Text ?? string.Empty).Trim();

        // 未编辑时保留原始字节数，避免非整 MiB 配置在显示/保存往返时被舍入。
        if (string.Equals(text, ToMiB(originalBytes), StringComparison.Ordinal)
            && originalBytes is >= 1 && originalBytes <= maxBytes)
        {
            bytes = originalBytes;
            return true;
        }

        if (decimal.TryParse(text, NumberStyles.AllowDecimalPoint, Invariant, out var mib)
            && mib > 0
            && mib <= (decimal)maxBytes / MiB)
        {
            var scaled = decimal.Round(mib * MiB, 0, MidpointRounding.AwayFromZero);
            if (scaled >= 1 && scaled <= maxBytes)
            {
                bytes = (long)scaled;
                return true;
            }
        }
        bytes = 0;
        MarkInvalid(input);
        return false;
    }

    private void MarkInvalid(Input input)
    {
        input.IsInvalid = true;
        _firstInvalid ??= input;
    }

    private void ClearValidation()
    {
        ValidationAlert.IsOpen = false;
        ValidationAlert.Title = "无法保存";
        _firstInvalid = null;
        EngineRetentionBox.IsInvalid = false;
        EngineMaxFilesBox.IsInvalid = false;
        EngineMaxFileBytesBox.IsInvalid = false;
        EngineMaxTotalBytesBox.IsInvalid = false;
        SoftwareRetentionBox.IsInvalid = false;
        SoftwareMaxFilesBox.IsInvalid = false;
        SoftwareMaxFileBytesBox.IsInvalid = false;
        SoftwareMaxTotalBytesBox.IsInvalid = false;
        CrashKeepFilesBox.IsInvalid = false;
        LogFolderBox.IsInvalid = false;
    }

    private static string ToMiB(long bytes) =>
        ((decimal)bytes / MiB).ToString("0.########################", Invariant);
}
