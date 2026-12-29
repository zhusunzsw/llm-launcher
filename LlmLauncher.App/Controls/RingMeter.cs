using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Media;

namespace LlmLauncher.Controls;

/// <summary>#77 GPU 利用率环：整圆轨道 + 占比弧，无读数只画轨道（百分比文本由外层绑定 PercentText 显示「—」）。</summary>
public sealed class RingMeter : Control
{
    /// <summary>#78 UIA（评审）：只有显式给了 AutomationProperties.Name 的仪表/火花条才进入无障碍树；
    /// 硬件区没命名的旧环/条不产生 unnamed Custom 节点，新卡的 named 环/火花条仍可读。</summary>
    protected override AutomationPeer OnCreateAutomationPeer()
        => string.IsNullOrEmpty(AutomationProperties.GetName(this)) ? null! : new ControlAutomationPeer(this);

    public static readonly StyledProperty<double?> ValueProperty =
        AvaloniaProperty.Register<RingMeter, double?>(nameof(Value));

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<RingMeter, IBrush?>(nameof(Stroke));

    public static readonly StyledProperty<IBrush?> TrackProperty =
        AvaloniaProperty.Register<RingMeter, IBrush?>(nameof(Track));

    static RingMeter()
    {
        AffectsRender<RingMeter>(ValueProperty, StrokeProperty, TrackProperty);
    }

    public double? Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public IBrush? Track
    {
        get => GetValue(TrackProperty);
        set => SetValue(TrackProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0) return;

        var stroke = Math.Max(2.0, size * 0.09);
        var inset = size * 0.045;
        var radius = Math.Max(1.0, size / 2.0 - inset - stroke / 2.0);
        var center = new Point(Bounds.Width / 2.0, Bounds.Height / 2.0);
        var track = Track ?? Brushes.SlateGray;
        context.DrawEllipse(null, new Pen { Brush = track, Thickness = stroke }, center, radius, radius);

        if (Value is not { } value) return;
        var fraction = Math.Clamp(value, 0.0, 1.0);
        if (fraction <= 0.0005) return;

        var pen = new Pen { Brush = Stroke ?? Brushes.CornflowerBlue, Thickness = stroke, LineCap = PenLineCap.Round };
        if (fraction >= 0.9995)
        {
            context.DrawEllipse(null, pen, center, radius, radius);
            return;
        }

        var start = -Math.PI / 2.0;
        var end = start + fraction * Math.PI * 2.0;
        var from = new Point(center.X + radius * Math.Cos(start), center.Y + radius * Math.Sin(start));
        var to = new Point(center.X + radius * Math.Cos(end), center.Y + radius * Math.Sin(end));
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(from, false);
            ctx.ArcTo(to, new Size(radius, radius), 0, fraction > 0.5, SweepDirection.Clockwise);
        }
        context.DrawGeometry(null, pen, geometry);
    }
}
