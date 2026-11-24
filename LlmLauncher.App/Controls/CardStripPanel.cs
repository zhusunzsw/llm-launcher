using System;
using System.Collections;
using System.Collections.Specialized;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;

namespace LlmLauncher.Controls;

/// <summary>
/// 模型卡片条的横向轻量布局面板：所有卡片等宽排成一行，滚轮横向滚动，
/// 点击 / 方向键选中。卡片本身仍是普通控件（DataTemplate 渲染），本面板只负责
/// 布局 + 命中测试 + 输入，不做任何 WinForms 时代的 DPI/Px() 换算 —— Avalonia
/// 默认 per-monitor DPI aware，DIP 就是逻辑像素。
/// </summary>
public sealed class CardStripPanel : Panel
{
    public static readonly StyledProperty<double> CardWidthProperty =
        AvaloniaProperty.Register<CardStripPanel, double>(nameof(CardWidth), 232d);

    public static readonly StyledProperty<double> CardHeightProperty =
        AvaloniaProperty.Register<CardStripPanel, double>(nameof(CardHeight), 76d);

    public static readonly StyledProperty<double> CardGapProperty =
        AvaloniaProperty.Register<CardStripPanel, double>(nameof(CardGap), 8d);

    public static readonly StyledProperty<int> SelectedIndexProperty =
        AvaloniaProperty.Register<CardStripPanel, int>(
            nameof(SelectedIndex), -1, defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<ICommand?> ItemClickCommandProperty =
        AvaloniaProperty.Register<CardStripPanel, ICommand?>(nameof(ItemClickCommand));

    public static readonly StyledProperty<IEnumerable?> ItemsSourceProperty =
        AvaloniaProperty.Register<CardStripPanel, IEnumerable?>(nameof(ItemsSource));

    public static readonly StyledProperty<IDataTemplate?> ItemTemplateProperty =
        AvaloniaProperty.Register<CardStripPanel, IDataTemplate?>(nameof(ItemTemplate));

    public double CardWidth
    {
        get => GetValue(CardWidthProperty);
        set => SetValue(CardWidthProperty, value);
    }

    public double CardHeight
    {
        get => GetValue(CardHeightProperty);
        set => SetValue(CardHeightProperty, value);
    }

    public double CardGap
    {
        get => GetValue(CardGapProperty);
        set => SetValue(CardGapProperty, value);
    }

    public int SelectedIndex
    {
        get => GetValue(SelectedIndexProperty);
        set => SetValue(SelectedIndexProperty, value);
    }

    /// <summary>参数是卡片序号（int），由 ViewModel 的 SelectModelCommand 接收。</summary>
    public ICommand? ItemClickCommand
    {
        get => GetValue(ItemClickCommandProperty);
        set => SetValue(ItemClickCommandProperty, value);
    }

    public IEnumerable? ItemsSource
    {
        get => GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public IDataTemplate? ItemTemplate
    {
        get => GetValue(ItemTemplateProperty);
        set => SetValue(ItemTemplateProperty, value);
    }

    private double _offset;
    private INotifyCollectionChanged? _itemsListener;
    private const double PadX = 4d;

    public CardStripPanel()
    {
        ClipToBounds = true;
        Focusable = true;
        IsTabStop = true;
    }

    static CardStripPanel()
    {
        ItemsSourceProperty.Changed.AddClassHandler<CardStripPanel>((p, _) => p.RebuildChildren());
        ItemTemplateProperty.Changed.AddClassHandler<CardStripPanel>((p, _) => p.RebuildChildren());
    }

    private void RebuildChildren()
    {
        if (_itemsListener is not null)
        {
            _itemsListener.CollectionChanged -= OnItemsCollectionChanged;
            _itemsListener = null;
        }
        Children.Clear();
        _offset = 0d;
        if (ItemsSource is IEnumerable items)
        {
            foreach (var item in items)
            {
                var control = ItemTemplate?.Build(item);
                if (control is null) continue;
                control.DataContext = item;
                Children.Add(control);
            }
            _itemsListener = items as INotifyCollectionChanged;
            if (_itemsListener is not null) _itemsListener.CollectionChanged += OnItemsCollectionChanged;
        }
        InvalidateMeasure();
    }

    private void OnItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildChildren();

    private double Step => CardWidth + CardGap;

    private double MaxOffset
    {
        get
        {
            var total = Children.Count * Step - CardGap;
            return Math.Max(0d, total - Bounds.Width);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var cardSize = new Size(CardWidth, CardHeight);
        foreach (var child in Children) child.Measure(cardSize);

        var total = Children.Count == 0 ? 0d : Children.Count * Step - CardGap;
        var width = double.IsInfinity(availableSize.Width)
            ? total
            : Math.Min(availableSize.Width, total);
        var height = double.IsInfinity(availableSize.Height)
            ? CardHeight
            : Math.Min(availableSize.Height, CardHeight);
        return new Size(Math.Max(0d, width), Math.Max(0d, height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _offset = Math.Clamp(_offset, 0d, MaxOffset);
        var x = PadX - _offset;
        foreach (var child in Children)
        {
            child.Arrange(new Rect(x, 0d, CardWidth, finalSize.Height));
            x += Step;
        }
        return finalSize;
    }

    /// <summary>命中测试：卡片间隙不算点中，避免误选。</summary>
    private int HitTest(Point p)
    {
        var step = Step;
        if (step <= 0) return -1;
        var raw = p.X + _offset - PadX;
        if (raw < 0) return -1;
        var i = (int)(raw / step);
        if (i < 0 || i >= Children.Count) return -1;
        return raw - i * step <= CardWidth ? i : -1;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var index = HitTest(e.GetPosition(this));
        if (index >= 0)
        {
            SelectedIndex = index;
            ItemClickCommand?.Execute(index);
            e.Handled = true;
        }
        Focus();
        base.OnPointerPressed(e);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (Children.Count > 0 && MaxOffset > 0)
        {
            _offset = Math.Clamp(_offset - e.Delta.Y * 56d, 0d, MaxOffset);
            InvalidateArrange();
            e.Handled = true;
        }
        base.OnPointerWheelChanged(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var count = Children.Count;
        if (count > 0)
        {
            var current = SelectedIndex;
            var target = current;
            switch (e.Key)
            {
                case Key.Left: target = current <= 0 ? count - 1 : current - 1; break;
                case Key.Right: target = current < 0 ? 0 : (current + 1) % count; break;
                case Key.Home: target = 0; break;
                case Key.End: target = count - 1; break;
                default: target = -1; break;
            }
            if (target >= 0)
            {
                SelectedIndex = target;
                ItemClickCommand?.Execute(target);
                EnsureVisible(target);
                e.Handled = true;
            }
        }
        base.OnKeyDown(e);
    }

    private void EnsureVisible(int index)
    {
        if (index < 0 || index >= Children.Count) return;
        var left = PadX + index * Step;
        var right = left + CardWidth;
        if (left < _offset) _offset = Math.Max(0d, left - PadX);
        else if (right > _offset + Bounds.Width) _offset = right - Bounds.Width;
        _offset = Math.Clamp(_offset, 0d, MaxOffset);
        InvalidateArrange();
    }
}
