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

    public ParamLine(string text, bool enabled = true, Action? changed = null)
    {
        _text = text;
        _enabled = enabled;
        _changed = changed;
    }

    public bool IsComment => _text.TrimStart().StartsWith("#", StringComparison.Ordinal);

    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, value))
            {
                Raise(nameof(IsComment));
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

/// <summary>准备页「服务参数」摘要内就地展开的 token 行编辑器（不另起对话框）。</summary>
public sealed partial class MainViewModel
{
    public ICommand ToggleParamEditorCommand { get; }
    public ICommand SaveParamDraftCommand { get; }
    public ICommand CancelParamDraftCommand { get; }
    public ICommand AddParamLineCommand { get; }
    public ICommand RemoveParamLineCommand { get; }

    public ObservableCollection<ParamLine> ParamLines { get; } = new();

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

    private void ToggleParamEditor()
    {
        if (IsParamEditorOpen) CancelParamDraft();
        else OpenParamEditor();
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
                if (line is not null) ParamLines.Add(new ParamLine(line.Text, line.Enabled, UpdateParamDraft));
        }
        else
        {
            var args = profile?.Args is { Count: > 0 } ? profile.Args
                : _selParam?.Args is { Count: > 0 } ? _selParam.Args
                : _selEngine.DefaultArgs;
            foreach (var arg in args) ParamLines.Add(new ParamLine(arg, true, UpdateParamDraft));
        }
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
    }

    private void AddParamLine()
    {
        if (!IsParamEditorOpen) return;
        ParamLines.Add(new ParamLine(string.Empty, true, UpdateParamDraft));
        UpdateParamDraft();
    }

    private void RemoveParamLine(ParamLine? line)
    {
        if (!IsParamEditorOpen || line is null || !ParamLines.Remove(line)) return;
        UpdateParamDraft();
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
        if (!CanSelectConfiguration || !IsParamEditorOpen || _selEngine is null || _selModel is null) return;
        var lines = SnapshotParamLines();
        var result = _ps.NormalizeEditorLines(lines, _selEngine,
            CatalogModelDir, CatalogTemplateDir, _catalog?.ModelFormats ?? Array.Empty<string>());
        if (result.HasLexicalError)
        {
            SetStatus("参数档保存失败：有行引号未闭合，旧配置保留不变", true);
            await _dialogs.ShowAsync("保存失败", "存在引号未闭合的参数行，无法安全解析为 token。",
                "请修正后再保存；旧参数档与启动命令均未改动。",
                new[] { new DialogAction("确定", "ok", ButtonVariant.Danger) });
            return;
        }
        var key = ConfigService.ModelKey(CatalogModelDir, _selModel.Path);
        var tag = CurrentParamTag() ?? "默认";
        if (!_cfg.SaveParamProfile(key, tag, result.Param.Args, lines, "UI token 行编辑器", out var error))
        {
            SetStatus("参数档保存失败：" + (error ?? "未知错误"), true);
            await _dialogs.ShowAsync("保存失败", error ?? "未知错误", "旧参数档保留不变，未半截落盘。",
                new[] { new DialogAction("确定", "ok", ButtonVariant.Danger) });
            return;
        }
        CancelParamDraft();
        RefreshAll(); // 重新读档并刷新 LaunchCommandText：预览与实际启动同源
        Audit("param.profile.saved", $"key={key}; tier={tag}; args={result.Param.Args.Count}");
        SetStatus($"已保存「{_selModel.Display}」的参数档（{result.Param.Args.Count} 项），启动命令已刷新");
    }
}
