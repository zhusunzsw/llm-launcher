using System.Collections.Generic;
using Avalonia.Media;
using LlmLauncher.Core;

namespace LlmLauncher.Services;

internal static class SemanticBrushes
{
    private static readonly Dictionary<LogRgb, IBrush> Cache = new();

    internal static IBrush Log(EngineLogLevel level) => FromRgb(LogClassify.ColorFor(level));

    internal static IBrush FromRgb(LogRgb rgb)
    {
        if (Cache.TryGetValue(rgb, out var brush)) return brush;
        brush = new SolidColorBrush(Color.FromRgb(rgb.R, rgb.G, rgb.B));
        Cache[rgb] = brush;
        return brush;
    }
}
