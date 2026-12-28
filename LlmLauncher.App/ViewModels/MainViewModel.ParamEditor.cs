using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using TKCode.Arc;
using LlmLauncher.Core;
using LlmLauncher.Data;
using LlmLauncher.Services;

namespace LlmLauncher.ViewModels;

public sealed class ParamLine : ObservableObject
{
    private readonly Action? _changed;
    private string _text = string.Empty;
    private bool _enabled = true;
    private int _displayIndex = 1;

    public ParamLine(string text, bool enabled = true, Action? changed = null)
    {
        _text = text;
        _enabled = enabled;
        _changed = changed;
    }

    public bool IsComment => _text.TrimStart().StartsWith("#", StringComparison.Ordinal);

    /// <summary>超过 40 字符的长 token（路径等）在参数面板中独占整行。</summary>
    public bool IsFullRow => _text.Length > 40;

    /// <summary>当前行号（从 1 开始），用于可访问名称；增删行后由集合变更统一刷新。</summary>
    public int DisplayIndex
    {
        get => _displayIndex;
        set
        {
            if (SetProperty(ref _displayIndex, value))
            {
                Raise(nameof(EnableAccessibleName));
                Raise(nameof(ValueAccessibleName));
                Raise(nameof(DeleteAccessibleName));
            }
        }
    }

    private string TokenSummary
    {
        get
        {
            var text = _text.Trim();
            if (text.Length == 0) return "（空）";
            return text.Length > 24 ? text[..24] + "…" : text;
        }
    }

    public string EnableAccessibleName => $"启用第 {DisplayIndex} 行参数 {TokenSummary}";
    public string ValueAccessibleName => $"第 {DisplayIndex} 行参数 {TokenSummary}";
    public string DeleteAccessibleName => $"删除第 {DisplayIndex} 行参数 {TokenSummary}";

    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, value))
            {
                Raise(nameof(IsComment));
                Raise(nameof(IsFullRow));
                Raise(nameof(EnableAccessibleName));
                Raise(nameof(ValueAccessibleName));
                Raise(nameof(DeleteAccessibleName));
                _changed?.Invoke();
            }
        }
    }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (SetProperty(ref _enabled, value)) _changed?.Invoke();
        }
    }
}

/// <summary>准备页左侧参数档行下方就地展开的 token 行编辑器（不另起对话框）。</summary>
public sealed partial class MainViewModel
{
    public ICommand ToggleParamEditorCommand { get; }
    public ICommand SaveParamDraftCommand { get; }
    public ICommand CancelParamDraftCommand { get; }
    public ICommand AddParamLineCommand { get; }
    public ICommand RemoveParamLineCommand { get; }
    public ICommand RestoreDefaultParamDraftCommand { get; }

    public ObservableCollection<ParamLine> ParamLines { get; } = new();

    private bool _paramDraftDirty;
    private bool _paramSwitchPromptOpen;
    private bool _applyingParamSwitch;

    private bool HasUnsavedParamDraft => IsParamEditorOpen && _paramDraftDirty;

    private bool _isParamEditorOpen;
    public bool IsParamEditorOpen
    {
        get => _isParamEditorOpen;
        private set
        {
            if (SetProperty(ref _isParamEditorOpen, value)) Raise(nameof(EditParamButtonText));
        }
    }

    public string EditParamButtonText => IsParamEditorOpen ? "收起参数编辑" : "编辑参数";

    /// <summary>参数面板标题：项数与当前档 token 行同源。</summary>
    public string ParamEditorHeaderText =>
        $"当前参数（每行一个 token，与 config.json 同源共 {ParamLines.Count} 项；勾选启用、直接修改）";

    private string _paramDraftPreviewText = string.Empty;
    public string ParamDraftPreviewText
    {
        get => _paramDraftPreviewText;
        private set => SetProperty(ref _paramDraftPreviewText, value);
    }

    private string _paramDraftDiagnosticText = string.Empty;
    public string ParamDraftDiagnosticText
    {
        get => _paramDraftDiagnosticText;
        private set
        {
            if (SetProperty(ref _paramDraftDiagnosticText, value)) Raise(nameof(HasParamDraftDiagnostics));
        }
    }

    public bool HasParamDraftDiagnostics => ParamDraftDiagnosticText.Length > 0;

    private bool _hasParamDraftLexicalError;

    private async Task ToggleParamEditorAsync()
    {
        if (!IsParamEditorOpen)
        {
            OpenParamEditor();
            return;
        }
        if (HasUnsavedParamDraft)
        {
            await ConfirmDraftBeforeSwitchAsync(() => { CancelParamDraft(); return Task.CompletedTask; });
            return;
        }
        CancelParamDraft();
    }

    private void OpenParamEditor()
    {
        if (!CanSelectConfiguration || _selEngine is null || _selModel is null) return;
        var profile = _cfg.GetParamProfile(CatalogModelDir, _selModel.Path, CurrentParamTag());
        ParamLines.Clear();
        var lines = profile?.Lines;
        if (lines is { Count: > 0 })
        {
            foreach (var line in lines)
                if (line is not null) ParamLines.Add(new ParamLine(line.Text, line.Enabled, MarkParamDraftDirty));
        }
        else
        {
            var args = profile?.Args is { Count: > 0 } ? profile.Args
                : _selParam?.Args is { Count: > 0 } ? _selParam.Args
                : _selEngine.DefaultArgs;
            foreach (var arg in args) ParamLines.Add(new ParamLine(arg, true, MarkParamDraftDirty));
        }
        _paramDraftDirty = false;
        IsParamEditorOpen = true;
        UpdateParamDraft();
    }

    private void CancelParamDraft()
    {
        IsParamEditorOpen = false;
        ParamLines.Clear();
        ParamDraftPreviewText = string.Empty;
        ParamDraftDiagnosticText = string.Empty;
        _hasParamDraftLexicalError = false;
        _paramDraftDirty = false;
    }

    private void AddParamLine()
    {
        if (!IsParamEditorOpen) return;
        ParamLines.Add(new ParamLine(string.Empty, true, MarkParamDraftDirty));
        _paramDraftDirty = true;
        UpdateParamDraft();
    }

    private void RemoveParamLine(ParamLine? line)
    {
        if (!IsParamEditorOpen || line is null || !ParamLines.Remove(line)) return;
        _paramDraftDirty = true;
        UpdateParamDraft();
    }

    private void RestoreDefaultParamDraft()
    {
        if (!IsParamEditorOpen || _selEngine is null || _selModel is null) return;
        ParamLines.Clear();
        foreach (var arg in _selEngine.DefaultArgs)
            ParamLines.Add(new ParamLine(arg, true, MarkParamDraftDirty));
        _paramDraftDirty = true;
        UpdateParamDraft();
    }

    private void MarkParamDraftDirty()
    {
        _paramDraftDirty = true;
        UpdateParamDraft();
    }

    private void RefreshParamLineIndexes()
    {
        for (var i = 0; i < ParamLines.Count; i++) ParamLines[i].DisplayIndex = i + 1;
    }

    private List<ParamEditorLine> SnapshotParamLines() => ParamLines.Select(l => new ParamEditorLine
    {
        Text = l.Text,
        Enabled = l.Enabled && !l.IsComment,
    }).ToList();

    private void UpdateParamDraft()
    {
        if (!IsParamEditorOpen || _selEngine is null || _selModel is null) return;
        var result = _ps.NormalizeEditorLines(SnapshotParamLines(), _selEngine,
            CatalogModelDir, CatalogTemplateDir, _catalog?.ModelFormats ?? Array.Empty<string>());
        if (result.Param.Args.Count > 0) result.Param.ProfileSource = "草稿";
        _hasParamDraftLexicalError = result.HasLexicalError;
        ParamDraftDiagnosticText = string.Join(Environment.NewLine, result.Diagnostics.Select(d => d.Message));
        var plan = LaunchPlanBuilder.Build(_selEngine, _selModel, result.Param, _selectedEnv, null, CurrentParamTier());
        ParamDraftPreviewText = plan.LogCommand;
    }

    private async Task SaveParamDraftAsync()
    {
        await SaveParamDraftCoreAsync();
    }

    private async Task<bool> SaveParamDraftCoreAsync()
    {
        if (!CanSelectConfiguration || !IsParamEditorOpen || _selEngine is null || _selModel is null) return false;
        var lines = SnapshotParamLines();
        var result = _ps.NormalizeEditorLines(lines, _selEngine,
            CatalogModelDir, CatalogTemplateDir, _catalog?.ModelFormats ?? Array.Empty<string>());
        if (result.HasLexicalError)
        {
            SetStatus("参数档保存失败：有行引号未闭合，旧配置保留不变", true);
            await _dialogs.ShowAsync("保存失败", "存在引号未闭合的参数行，无法安全解析为 token。",
                "请修正后再保存；旧参数档与启动命令均未改动。",
                new[] { new DialogAction("确定", "ok", ButtonVariant.Danger) });
            return false;
        }
        if (LaunchProbe.FindEndpoint(result.Param.Args) is null)
        {
            var choice = await _dialogs.ShowAsync("缺少有效 --host / --port",
                "当前参数档没有可定位的服务端点，就绪探测、端口占用预检、测速与监控可能不可用。",
                "纯命令行引擎可显式选择「仍然保存」豁免；否则请返回补上有效的 --host 与 --port。",
                new[]
                {
                    new DialogAction("仍然保存（仅命令行使用）", "save_anyway", ButtonVariant.Danger),
                    new DialogAction("返回修改", "back", ButtonVariant.Primary),
                });
            if (!string.Equals(choice as string, "save_anyway", StringComparison.Ordinal)) return false;
        }
        var key = ConfigService.ModelKey(CatalogModelDir, _selModel.Path);
        var tag = CurrentParamTag() ?? "默认";
        if (!_cfg.SaveParamProfile(key, tag, result.Param.Args, lines, "UI token 行编辑器", out var error))
        {
            SetStatus("参数档保存失败：" + (error ?? "未知错误"), true);
            await _dialogs.ShowAsync("保存失败", error ?? "未知错误", "旧参数档保留不变，未半截落盘。",
                new[] { new DialogAction("确定", "ok", ButtonVariant.Danger) });
            return false;
        }
        CancelParamDraft();
        RefreshAll(); // 重新读档并刷新 LaunchCommandText：预览与实际启动同源
        Audit("param.profile.saved", $"key={key}; tier={tag}; args={result.Param.Args.Count}");
        SetStatus($"已保存「{_selModel.Display}」的参数档（{result.Param.Args.Count} 项），启动命令已刷新");
        return true;
    }

    private async Task ConfirmDraftBeforeSwitchAsync(Func<Task> applySwitch)
    {
        if (_paramSwitchPromptOpen) return;
        _paramSwitchPromptOpen = true;
        try
        {
            var choice = await _dialogs.ShowAsync("未保存的参数草稿",
                "切换前如何处理当前参数草稿？",
                "切换引擎、模型或参数档会重新读取参数档，当前草稿尚未保存。",
                new[]
                {
                    new DialogAction("保存", "save", ButtonVariant.Primary),
                    new DialogAction("放弃", "discard", ButtonVariant.Danger),
                    new DialogAction("取消", "cancel", ButtonVariant.Ghost),
                });
            if (string.Equals(choice as string, "save", StringComparison.Ordinal))
            {
                if (!await SaveParamDraftCoreAsync()) return;
            }
            else if (string.Equals(choice as string, "discard", StringComparison.Ordinal))
            {
                CancelParamDraft();
            }
            else
            {
                return;
            }
            _applyingParamSwitch = true;
            try { await applySwitch(); }
            finally { _applyingParamSwitch = false; }
        }
        finally
        {
            _paramSwitchPromptOpen = false;
        }
    }
}
