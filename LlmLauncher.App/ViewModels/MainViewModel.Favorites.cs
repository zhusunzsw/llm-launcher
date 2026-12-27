using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using TKCode.Arc;
using LlmLauncher.Core;

namespace LlmLauncher.ViewModels;

public sealed class FavoriteChoice
{
    private readonly RelayCommand _apply;
    internal FavoriteChoice(string name, string detail, string note, string unavailableReason,
        RelayCommand apply, ICommand edit, ICommand remove)
    {
        Name = name; Detail = detail; Note = note; UnavailableReason = unavailableReason;
        _apply = apply; EditCommand = edit; RemoveCommand = remove;
    }
    public string Name { get; }
    public string Detail { get; }
    public string Note { get; }
    public bool HasNote => Note.Length > 0;
    public string UnavailableReason { get; }
    public bool IsUnavailable => UnavailableReason.Length > 0;
    public ICommand ApplyCommand => _apply;
    public ICommand EditCommand { get; }
    public ICommand RemoveCommand { get; }
    internal void RefreshCanExecute() => _apply.RaiseCanExecuteChanged();
}

public sealed partial class MainViewModel
{
    private bool _favoriteDialogOpen;
    public ObservableCollection<FavoriteChoice> Favorites { get; } = new();
    public bool HasFavorites => Favorites.Count > 0;
    public bool CanPinFavorite => CanSelectConfiguration && _selEngine is not null && _selModel is not null && !_favoriteDialogOpen;
    public string PinFavoriteText => CurrentFavorite() is null ? "固定当前组合" : "编辑当前常用组合";
    public ICommand PinFavoriteCommand { get; private set; } = null!;

    private void InitializeFavorites()
        => PinFavoriteCommand = new RelayCommand(_ => _ = EditFavoriteAsync(CurrentFavorite()), _ => CanPinFavorite);

    private UiState.Favorite? CurrentFavorite()
    {
        var current = CaptureFavorite();
        return current is null ? null : _ui.Favorites.FirstOrDefault(f => FavoriteSelection.SameCombination(f, current));
    }

    private UiState.Favorite? CaptureFavorite() => _selEngine is null || _selModel is null ? null : new UiState.Favorite
    {
        Engine = _selEngine.Name, Model = CurrentModelKey(),
        Preset = !_selEngine.ModelIsConfigFile && SelectedPresetIndex > 0 && SelectedPresetIndex < Presets.Count
            ? Presets[SelectedPresetIndex].Tag : string.Empty,
        Name = _selModel.Display + (SelectedPresetIndex > 0 && SelectedPresetIndex < Presets.Count
            ? " · " + Presets[SelectedPresetIndex].Label : string.Empty),
    };

    private void RefreshFavoriteCommands()
    {
        Raise(nameof(CanPinFavorite));
        Raise(nameof(PinFavoriteText));
        (PinFavoriteCommand as RelayCommand)?.RaiseCanExecuteChanged();
        foreach (var favorite in Favorites) favorite.RefreshCanExecute();
    }

    private void RefreshFavorites()
    {
        Favorites.Clear();
        foreach (var favorite in _ui.Favorites)
        {
            var resolved = FavoriteSelection.Resolve(favorite, _catalog);
            var engine = resolved.Engine?.Display ?? favorite.Engine;
            var detail = $"{engine} · {Path.GetFileName(favorite.Model)} · {(string.IsNullOrEmpty(favorite.Preset) ? "默认" : favorite.Preset)}";
            Favorites.Add(new FavoriteChoice(favorite.Name ?? string.Empty, detail, favorite.Note ?? string.Empty,
                resolved.UnavailableReason,
                new RelayCommand(_ => ApplyFavorite(favorite),
                    _ => CanSelectConfiguration && FavoriteSelection.Resolve(favorite, _catalog).Available),
                new RelayCommand(_ => _ = EditFavoriteAsync(favorite)),
                new RelayCommand(_ => RemoveFavorite(favorite))));
        }
        Raise(nameof(HasFavorites));
        RefreshFavoriteCommands();
    }

    private async Task EditFavoriteAsync(UiState.Favorite? existing)
    {
        if (_favoriteDialogOpen || _closing) return;
        if (existing is null && !CanPinFavorite) return;
        var target = existing ?? CaptureFavorite();
        if (target is null) return;
        _favoriteDialogOpen = true;
        RefreshFavoriteCommands();
        try
        {
            var nameBox = new Input { Text = target.Name, Placeholder = "例如：日常代码（1 至 60 字符）" };
            var noteBox = new Textarea { Text = target.Note, Label = "用途备注（可选，最多 300 字符）", MinHeight = 90 };
            AutomationProperties.SetName(nameBox, "常用组合名称");
            AutomationProperties.SetName(noteBox, "常用组合用途备注");
            var validation = new Alert { Tone = AlertTone.Warning, Title = "请检查输入", IsOpen = false };
            var body = new StackPanel { Spacing = 10, MinWidth = 340, MaxWidth = 560 };
            body.Children.Add(new TextBlock { Text = "名称", FontSize = 12 });
            body.Children.Add(nameBox);
            body.Children.Add(noteBox);
            body.Children.Add(new TextBlock
            {
                Text = target.Engine + " · " + target.Model + " · " +
                    (string.IsNullOrEmpty(target.Preset) ? "默认档" : target.Preset),
                TextWrapping = TextWrapping.Wrap, FontSize = 11,
            });
            body.Children.Add(validation);
            while (!_closing)
            {
                var result = await _dialogs.ShowAsync(existing is null ? "固定常用组合" : "编辑常用组合", body,
                    "保存引擎、模型与参数档的选择，环境变量仍按模型读取。",
                    new DialogAction("取消", "cancel", ButtonVariant.Secondary),
                    new DialogAction("保存", "save", ButtonVariant.Primary));
                if (!string.Equals(result as string, "save", StringComparison.Ordinal) || _closing) return;
                var candidate = new UiState.Favorite
                {
                    Name = nameBox.Text ?? string.Empty, Note = noteBox.Text ?? string.Empty,
                    Engine = target.Engine, Model = target.Model, Preset = target.Preset,
                };
                if (!FavoriteSelection.TryUpsert(_ui.Favorites, candidate, out var error))
                {
                    validation.Content = error;
                    validation.IsOpen = true;
                    continue;
                }
                _ui.Save(_cfg.StateRoot);
                RefreshFavorites();
                SetStatus("已保存常用组合「" + candidate.Name.Trim() + "」");
                return;
            }
        }
        finally
        {
            _favoriteDialogOpen = false;
            RefreshFavoriteCommands();
        }
    }

    private void RemoveFavorite(UiState.Favorite favorite)
    {
        if (_favoriteDialogOpen) return;
        _ui.Favorites.RemoveAll(f => FavoriteSelection.SameCombination(f, favorite));
        _ui.Save(_cfg.StateRoot);
        RefreshFavorites();
        SetStatus("已取消固定「" + favorite.Name + "」");
    }

    private void ApplyFavorite(UiState.Favorite favorite)
    {
        if (HasUnsavedParamDraft)
        {
            _ = ConfirmDraftBeforeSwitchAsync(() => { ApplyFavoriteCore(favorite); return Task.CompletedTask; });
            return;
        }
        ApplyFavoriteCore(favorite);
    }

    private void ApplyFavoriteCore(UiState.Favorite favorite)
    {
        if (!CanSelectConfiguration) { SetStatus("请先停止服务，再切回常用组合", true); return; }
        var resolved = FavoriteSelection.Resolve(favorite, _catalog);
        if (!resolved.Available) { SetStatus(resolved.UnavailableReason, true); return; }
        var model = resolved.Model!;
        var tier = model.Presets.FirstOrDefault(p => string.Equals(p.Tag, favorite.Preset, StringComparison.OrdinalIgnoreCase));
        if (!File.Exists(model.Path) || (!string.IsNullOrEmpty(favorite.Preset) && tier is null))
        {
            SetStatus("常用组合的模型或参数档已不存在，请重新扫描目录", true);
            return;
        }
        if (!RestoreSelection(favorite.Engine, favorite.Model)) return;
        var index = string.IsNullOrEmpty(favorite.Preset) ? 0 :
            Presets.ToList().FindIndex(p => string.Equals(p.Tag, favorite.Preset, StringComparison.OrdinalIgnoreCase));
        if (index < 0) { SetStatus("常用组合的参数档已不存在", true); return; }
        SelectedPresetIndex = index;
        CurrentPresetLabel = Presets[index].Label;
        ReloadParam();
        SetStatus("已切回常用组合「" + favorite.Name + "」");
    }
}
