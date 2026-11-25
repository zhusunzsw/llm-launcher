using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace LlmLauncher.Controls;

/// <summary>
/// AV-08 监控瓦片自绘条：fraction 画填充比例，series 画 60 点迷你折线。
/// 两者都为 null 时整条隐藏（不画 0%，避免把「没读数」读成「0%」）。
/// <para>必须用自绘而不是 Arc <c>Sparkline</c> / <c>LineChart</c>：后者的
/// <c>ChartSeries.Values</c> 缺值按 0 处理，无法表达 <c>double?[]</c> 中 null=断线的语义。</para>
/// </summary>
public sealed class MetricBar : Control
{
    private static readonly IBrush TrackBrush = new SolidColorBrush(Color.FromRgb(0x23, 0x2a, 0x35));
    private static readonly Dictionary<Color, BrushSet> BrushCache = new();

    public static readonly StyledProperty<double?> FractionProperty =
        AvaloniaProperty.Register<MetricBar, double?>(nameof(Fraction));

    public static readonly StyledProperty<double?[]?> SeriesProperty =
        AvaloniaProperty.Register<MetricBar, double?[]?>(nameof(Series));

    public static readonly StyledProperty<Color> FillProperty =
        AvaloniaProperty.Register<MetricBar, Color>(nameof(Fill), Color.FromRgb(0x3f, 0xb9, 0x50));

    public MetricBar() => IsVisible = false;   // 首帧还没绑定时也隐藏，绝不显示空轨道

    /// <summary>0..1 的填充比例；null = 没有天然上限的量（功耗/速度/存活时间）不画条。</summary>
    public double? Fraction
    {
        get => GetValue(FractionProperty);
        set => SetValue(FractionProperty, value);
    }

    /// <summary>归一化到 0..1 的历史点，null 项 = 那一秒没读数，画成断点而不是拉到 0。</summary>
    public double?[]? Series
    {
        get => GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    /// <summary>条 / 线颜色。有折线时填充压暗到 alpha 70，让线浮在上面。</summary>
    public Color Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FractionProperty || change.Property == SeriesProperty)
        {
            IsVisible = Fraction is not null || Series is not null;
            InvalidateVisual();
        }
        else if (change.Property == FillProperty)
            InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 0 || h <= 0) return;

        context.FillRectangle(TrackBrush, new Rect(0, 0, w, h));

        if (Fraction is { } f)
        {
            var fw = Math.Clamp(f, 0.0, 1.0) * w;
            if (fw > 0)
                context.FillRectangle(
                    Series is null ? GetBrushSet(Fill).Solid : GetBrushSet(Fill).Dimmed,
                    new Rect(0, 0, fw, h));
        }

        if (Series is not { Length: >= 2 } s) return;

        var pen = GetBrushSet(Fill).Pen;
        Point? prev = null;
        var last = s.Length - 1;
        var span = Math.Max(1.0, w - 1.0);
        var rise = Math.Max(1.0, h - 3.0);
        for (var i = 0; i <= last; i++)
        {
            if (s[i] is not { } v)
            {
                prev = null;   // null = 那一秒没读数，断开而不是拉到 0
                continue;
            }
            var pt = new Point(i * span / last, (h - 1.0) - Math.Clamp(v, 0.0, 1.0) * rise - 1.0);
            if (prev is { } p0) context.DrawLine(pen, p0, pt);
            prev = pt;
        }
    }

    private static BrushSet GetBrushSet(Color color)
    {
        if (BrushCache.TryGetValue(color, out var set)) return set;
        set = new BrushSet(
            new SolidColorBrush(color),
            new SolidColorBrush(Color.FromArgb(70, color.R, color.G, color.B)),
            new Pen(new SolidColorBrush(color), 1.4));
        BrushCache[color] = set;
        return set;
    }

    private sealed record BrushSet(IBrush Solid, IBrush Dimmed, Pen Pen);
}
