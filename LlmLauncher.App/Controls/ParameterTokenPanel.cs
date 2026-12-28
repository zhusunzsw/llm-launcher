using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;

namespace LlmLauncher.Controls;

/// <summary>
/// 准备页参数 token 行面板：默认两列等宽排布，超长 token（路径等）通过
/// <see cref="FullRowProperty"/> 独占整行。逐行累计高度，不按奇偶配对，
/// 增删行后已有行不会重排。
/// </summary>
public sealed class ParameterTokenPanel : Panel
{
    private const double ColumnGap = 8;
    private const double RowGap = 2;

    public static readonly AttachedProperty<bool> FullRowProperty =
        AvaloniaProperty.RegisterAttached<ParameterTokenPanel, Control, bool>("FullRow");

    static ParameterTokenPanel()
    {
        FullRowProperty.Changed.AddClassHandler<Control>((control, _) =>
            (control.Parent as Layoutable)?.InvalidateMeasure());
    }

    public static bool GetFullRow(Control control) => control.GetValue(FullRowProperty);

    public static void SetFullRow(Control control, bool value) => control.SetValue(FullRowProperty, value);

    /// <summary>ItemsControl 的容器是 ContentPresenter，附加属性挂在其 DataTemplate 根元素上，需向内取一层。</summary>
    private static bool ResolveFullRow(Control child)
        => GetFullRow(child)
           || (child is ContentPresenter presenter && presenter.Child is Control inner && GetFullRow(inner));

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = availableSize.Width;
        var colWidth = double.IsInfinity(width) ? double.PositiveInfinity : Math.Max(0, (width - ColumnGap) / 2);
        var height = 0d;
        var rowHeight = 0d;
        var col = 0;
        var anyRow = false;

        foreach (var child in Children)
        {
            if (!child.IsVisible) continue;
            var full = ResolveFullRow(child);
            if (full && col != 0)
            {
                height += (anyRow ? RowGap : 0) + rowHeight;
                anyRow = true;
                rowHeight = 0;
                col = 0;
            }

            child.Measure(new Size(full ? width : colWidth, double.PositiveInfinity));
            rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            col++;

            if (full || col == 2)
            {
                height += (anyRow ? RowGap : 0) + rowHeight;
                anyRow = true;
                rowHeight = 0;
                col = 0;
            }
        }

        if (col != 0) height += (anyRow ? RowGap : 0) + rowHeight;
        return new Size(double.IsInfinity(width) ? 0 : width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var width = finalSize.Width;
        var colWidth = Math.Max(0, (width - ColumnGap) / 2);
        var y = 0d;
        var rowHeight = 0d;
        var col = 0;

        foreach (var child in Children)
        {
            if (!child.IsVisible) continue;
            var full = ResolveFullRow(child);
            if (full && col != 0)
            {
                y += rowHeight + RowGap;
                rowHeight = 0;
                col = 0;
            }

            var w = full ? width : colWidth;
            var x = col == 0 ? 0 : colWidth + ColumnGap;
            var h = child.DesiredSize.Height;
            child.Arrange(new Rect(x, y, w, h));
            rowHeight = Math.Max(rowHeight, h);
            col++;

            if (full || col == 2)
            {
                y += rowHeight + RowGap;
                rowHeight = 0;
                col = 0;
            }
        }

        return finalSize;
    }
}
