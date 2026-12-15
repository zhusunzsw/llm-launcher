using System;
using System.Collections.Generic;
using System.Linq;
using LlmLauncher.Data;

namespace LlmLauncher.Core;

public sealed record FavoriteResolution(Engine? Engine, Model? Model, string UnavailableReason)
{
    public bool Available => Engine is not null && Model is not null && UnavailableReason.Length == 0;
}

/// <summary>固定组合只引用目录快照里的选择；具名档失效时不静默改用默认档。</summary>
public static class FavoriteSelection
{
    public static bool SameCombination(UiState.Favorite left, UiState.Favorite right) =>
        string.Equals(left.Engine, right.Engine, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(NormalizeKey(left.Model), NormalizeKey(right.Model), StringComparison.OrdinalIgnoreCase) &&
        string.Equals(left.Preset, right.Preset, StringComparison.OrdinalIgnoreCase);

    private static string NormalizeKey(string? value) => (value ?? string.Empty).Replace('\\', '/');

    public static bool TryUpsert(List<UiState.Favorite> favorites, UiState.Favorite candidate, out string error)
    {
        var name = (candidate.Name ?? string.Empty).Trim();
        var note = (candidate.Note ?? string.Empty).Trim();
        error = name.Length is 0 or > 60 ? "名称需填写 1 至 60 个字符。"
            : name.Contains('\n') || name.Contains('\r') ? "名称请写在一行。"
            : note.Length > 300 ? "备注最多 300 个字符。"
            : string.IsNullOrWhiteSpace(candidate.Engine) || string.IsNullOrWhiteSpace(candidate.Model)
                ? "请先选择引擎和模型。" : string.Empty;
        if (error.Length > 0) return false;

        var next = new UiState.Favorite
        {
            Name = name, Note = note, Engine = candidate.Engine,
            Model = NormalizeKey(candidate.Model), Preset = candidate.Preset ?? string.Empty,
        };
        var index = favorites.FindIndex(f => SameCombination(f, next));
        if (index < 0) favorites.Add(next);
        else
        {
            favorites[index] = next;
            for (var i = favorites.Count - 1; i > index; i--)
                if (SameCombination(favorites[i], next)) favorites.RemoveAt(i);
        }
        return true;
    }

    public static FavoriteResolution Resolve(UiState.Favorite favorite, CatalogSnapshot? catalog)
    {
        if (catalog is null) return new(null, null, "等待目录扫描");
        var engine = catalog.Engines.FirstOrDefault(e =>
            string.Equals(e.Name, favorite.Engine, StringComparison.OrdinalIgnoreCase));
        if (engine is null) return new(null, null, "引擎已不在当前配置中");
        var model = catalog.ModelsFor(engine.Name).FirstOrDefault(m =>
            string.Equals(ConfigService.ModelKey(catalog.ModelDir, m.Path), NormalizeKey(favorite.Model),
                StringComparison.OrdinalIgnoreCase));
        if (model is null) return new(engine, null, "模型已不在当前目录中");
        if (!string.IsNullOrEmpty(favorite.Preset) &&
            (engine.ModelIsConfigFile || !model.Presets.Any(p =>
                string.Equals(p.Tag, favorite.Preset, StringComparison.OrdinalIgnoreCase))))
            return new(engine, model, "参数档已不存在：" + favorite.Preset);
        return new(engine, model, string.Empty);
    }

    public static void RunSelfTest()
    {
        var favorites = new List<UiState.Favorite>();
        var first = new UiState.Favorite
            { Name = " 日常代码 ", Note = " 稳定档 ", Engine = "e", Model = "folder/model.gguf", Preset = "long" };
        Check(TryUpsert(favorites, first, out _) && favorites.Count == 1, "insert favorite");
        Check(favorites[0].Name == "日常代码" && favorites[0].Note == "稳定档", "trim favorite metadata");
        Check(TryUpsert(favorites, new UiState.Favorite
            { Name = "长文", Engine = "E", Model = "folder\\model.gguf", Preset = "LONG" }, out _) &&
              favorites.Count == 1 && favorites[0].Name == "长文", "deduplicate combination ignoring case and slashes");
        Check(!TryUpsert(favorites, new UiState.Favorite { Name = " ", Engine = "e", Model = "m" }, out _),
            "reject empty favorite name");
        Check(!TryUpsert(favorites, new UiState.Favorite { Name = "n", Note = new string('x', 301), Engine = "e", Model = "m" }, out _),
            "reject oversized favorite note");
        var engine = new Engine { Name = "e" };
        var model = new Model
        {
            Path = System.IO.Path.Combine("C:\\favorite-selftest", "folder", "model.gguf"),
            Presets = new[] { new ParamTier("long", "long.txt") },
        };
        var catalog = new CatalogSnapshot(1, "", "C:\\favorite-selftest", "", Array.Empty<string>(),
            new[] { engine }, new Dictionary<string, IReadOnlyList<Model>> { ["e"] = new[] { model } },
            Array.Empty<CatalogDiagnostic>());
        Check(Resolve(first, catalog).Available, "resolve exact favorite");
        Check(!Resolve(new UiState.Favorite { Engine = "gone", Model = first.Model }, catalog).Available, "missing favorite engine");
        Check(!Resolve(new UiState.Favorite { Engine = "e", Model = "gone.gguf" }, catalog).Available, "missing favorite model");
        var missingTier = Resolve(new UiState.Favorite { Engine = "e", Model = first.Model, Preset = "gone" }, catalog);
        Check(!missingTier.Available && missingTier.UnavailableReason.Contains("参数档", StringComparison.Ordinal),
            "missing favorite tier never falls back");
        Check(Resolve(new UiState.Favorite { Engine = "e", Model = first.Model }, catalog).Available, "resolve default favorite");
        Check(TryUpsert(favorites, new UiState.Favorite { Name = "默认", Engine = "e", Model = first.Model }, out _) &&
              favorites.Count == 2, "different tiers remain separate favorites");
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("FavoriteSelection selftest failed: " + name);
    }
}
