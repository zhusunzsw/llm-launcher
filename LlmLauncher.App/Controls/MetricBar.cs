using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Media;
using LlmLauncher.Theme;
using TKCode.Arc.DesignTokens;

namespace LlmLauncher.Controls;

/// <summary>
/// AV-08 监控瓦片自绘条：fraction 画填充比例，series 画 60 点迷你折线。
/// 两者都为 null 时整条隐藏（不画 0%，避免把「没读数」读成「0%」）。
/// <para>必须用自绘而不是 Arc <c>Sparkline</c> / <c>LineChart</c>：后者的
/// <c>ChartSeries.Values</c> 缺值按 0 处理，无法表达 <c>double?[]</c> 中 null=断线的语义。</para>
/// </summary>
public sealed class MetricBar : Control
{
    /// <summary>#78 UIA（评审）：只有显式给了 AutomationProperties.Name 的仪表/火花条才进入无障碍树；
    /// 硬件区没命名的旧环/条不产生 unnamed Custom 节点，新卡的 named 环/火花条仍可读。</summary>
    protected override AutomationPeer OnCreateAutomationPeer()
        => string.IsNullOrEmpty(AutomationProperties.GetName(this)) ? null! : new ControlAutomationPeer(this);

    private static readonly IBrush TrackBrush = new SolidColorBrush(Palette.ColorOf(ArcDesignTokenKind.ControlTrack));
    private static readonly Color DefaultFill = Palette.ColorOf(ArcDesignTokenKind.Success);
    private static readonly Dictionary<Color, BrushSet> BrushCache = new();

    public static readonly StyledProperty<double?> FractionProperty =
        AvaloniaProperty.Register<MetricBar, double?>(nameof(Fraction));

    public static readonly StyledProperty<double?[]?> SeriesProperty =
        AvaloniaProperty.Register<MetricBar, double?[]?>(nameof(Series));

    /// <summary>没有历史时也画一条基线：卡片空态需要「这里有个趋势位」，而不是整块消失。</summary>
    public static readonly StyledProperty<bool> ShowBaselineProperty =
        AvaloniaProperty.Register<MetricBar, bool>(nameof(ShowBaseline));

    public static readonly StyledProperty<Color> FillProperty =
        AvaloniaProperty.Register<MetricBar, Color>(nameof(Fill), DefaultFill);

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

    /// <summary>没有历史时也画一条基线（卡片空态保留趋势位）。</summary>
    public bool ShowBaseline
    {
        get => GetValue(ShowBaselineProperty);
        set => SetValue(ShowBaselineProperty, value);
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

        // 只有 fraction、没有历史时才是「进度条」形态（主窗运行页那一排还在用）；有历史就只画火花线。
        if (Series is null && Fraction is { } f)
        {
            context.FillRectangle(TrackBrush, new Rect(0, 0, w, h));
            var fw = Math.Clamp(f, 0.0, 1.0) * w;
            if (fw > 0) context.FillRectangle(GetBrushSet(Fill).Solid, new Rect(0, 0, fw, h));
            return;
        }

        if (Series is not { Length: >= 2 } s)
        {
            if (ShowBaseline) context.DrawLine(BaselinePen, new Point(0, h - 1.5), new Point(w, h - 1.5));
            return;
        }

        var pen = GetBrushSet(Fill).Pen;
        var area = GetBrushSet(Fill).Area;
        context.DrawLine(BaselinePen, new Point(0, h - 1.5), new Point(w, h - 1.5));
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
            _points[i] = pt;
        }

        // 面积填充（线下方到基线）读起来是「这段时间的用量体积」，比一条 1.4 px 细线更容易看出趋势。
        var geo = new StreamGeometry();
        using (var gc = geo.Open())
        {
            var started = false;
            for (var i = 0; i <= last; i++)
            {
                if (s[i] is null) { started = false; continue; }
                if (!started) { gc.BeginFigure(new Point(_points[i].X, h - 1.5), true); started = true; }
                else gc.LineTo(_points[i]);
            }
            if (started && s[last] is not null) gc.LineTo(new Point(_points[last].X, h - 1.5));
        }
        context.DrawGeometry(area, null, geo);

        // 末端点：一眼看出「现在在哪」，60 个点的图也需要一个落点。
        if (s[last] is not null)
            context.DrawEllipse(GetBrushSet(Fill).Solid, null, _points[last], 2.4, 2.4);
    }

    private readonly Point[] _points = new Point[120];

    private static BrushSet GetBrushSet(Color color)
    {
        if (BrushCache.TryGetValue(color, out var set)) return set;
        set = new BrushSet(
            new SolidColorBrush(color),
            new SolidColorBrush(Color.FromArgb(70, color.R, color.G, color.B)),
            new Pen(new SolidColorBrush(color), 1.4),
            new SolidColorBrush(Color.FromArgb(38, color.R, color.G, color.B)));
        BrushCache[color] = set;
        return set;
    }

    private static readonly Pen BaselinePen = CreateBaselinePen();

    private static Pen CreateBaselinePen()
    {
        var c = Palette.ColorOf(ArcDesignTokenKind.TextMuted);
        return new Pen(new SolidColorBrush(Color.FromArgb(46, c.R, c.G, c.B)), 1);
    }

    private sealed record BrushSet(IBrush Solid, IBrush Dimmed, Pen Pen, IBrush Area);
}
