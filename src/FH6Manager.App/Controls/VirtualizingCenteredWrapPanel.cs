using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace FH6Manager.App.Controls;

/// <summary>
/// 固定槽位虚拟化居中换行面板（实现 VirtualizingPanel + IScrollInfo）：
/// - 按 ZoomScale 精确 O(1) 计算每行列数与任意下标的坐标，仅实例化可视区域 ± 1 行缓冲容器；
/// - 1200+ 涂装时常驻可视化容器仅约 16~30 个，彻底消除冷启动大量创建 ListBoxItem 的 UI 冻结；
/// - 保持原有每行整体居中布局，支持 25%–150% 缩放、滚轮平滑滚动、键盘导航与 Extended 多选；
/// - 通过 VisibleRangeChanged 通知视口内索引范围，配合按需视口优先缩略图解码。
/// </summary>
public sealed class VirtualizingCenteredWrapPanel : VirtualizingPanel, IScrollInfo
{
    public static readonly DependencyProperty ItemBaseWidthProperty = DependencyProperty.Register(
        nameof(ItemBaseWidth),
        typeof(double),
        typeof(VirtualizingCenteredWrapPanel),
        new FrameworkPropertyMetadata(252.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ItemBaseHeightProperty = DependencyProperty.Register(
        nameof(ItemBaseHeight),
        typeof(double),
        typeof(VirtualizingCenteredWrapPanel),
        new FrameworkPropertyMetadata(220.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ItemSpacingXProperty = DependencyProperty.Register(
        nameof(ItemSpacingX),
        typeof(double),
        typeof(VirtualizingCenteredWrapPanel),
        new FrameworkPropertyMetadata(16.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ItemSpacingYProperty = DependencyProperty.Register(
        nameof(ItemSpacingY),
        typeof(double),
        typeof(VirtualizingCenteredWrapPanel),
        new FrameworkPropertyMetadata(16.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ZoomScaleProperty = DependencyProperty.Register(
        nameof(ZoomScale),
        typeof(double),
        typeof(VirtualizingCenteredWrapPanel),
        new FrameworkPropertyMetadata(0.85, FrameworkPropertyMetadataOptions.AffectsMeasure, null, CoerceZoomScale));

    private static object CoerceZoomScale(DependencyObject d, object baseValue) =>
        baseValue is double v && double.IsFinite(v) ? Math.Clamp(v, 0.25, 1.5) : 0.85;

    public double ItemBaseWidth
    {
        get => (double)GetValue(ItemBaseWidthProperty);
        set => SetValue(ItemBaseWidthProperty, value);
    }

    public double ItemBaseHeight
    {
        get => (double)GetValue(ItemBaseHeightProperty);
        set => SetValue(ItemBaseHeightProperty, value);
    }

    public double ItemSpacingX
    {
        get => (double)GetValue(ItemSpacingXProperty);
        set => SetValue(ItemSpacingXProperty, value);
    }

    public double ItemSpacingY
    {
        get => (double)GetValue(ItemSpacingYProperty);
        set => SetValue(ItemSpacingYProperty, value);
    }

    public double ZoomScale
    {
        get => (double)GetValue(ZoomScaleProperty);
        set => SetValue(ZoomScaleProperty, value);
    }

    private const double LineScrollDelta = 48.0;
    private const double WheelScrollDelta = 96.0;

    private Size _extent;
    private Size _viewport;
    private double _verticalOffset;
    private int _cols = 1;
    private double _itemW = 252.0 * 0.85;
    private double _itemH = 220.0 * 0.85;
    private int _firstRealizedIndex = -1;
    private int _lastRealizedIndex = -1;
    private int _lastNotifiedFirst = -1;
    private int _lastNotifiedLast = -1;

    public int FirstRealizedIndex => _firstRealizedIndex;
    public int LastRealizedIndex => _lastRealizedIndex;

    /// <summary>可视及缓冲行对应的项索引区间变化时触发（供视口优先缩略图调度使用）。</summary>
    public event Action<int, int>? VisibleRangeChanged;

    public bool CanVerticallyScroll { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => 0;
    public double VerticalOffset => _verticalOffset;
    public ScrollViewer? ScrollOwner { get; set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        // WPF 约定：必须先访问 InternalChildren 再访问 ItemContainerGenerator，否则生成器可能未初始化。
        var children = InternalChildren;
        var generator = ItemContainerGenerator;
        var itemsControl = ItemsControl.GetItemsOwner(this);
        var itemCount = itemsControl?.HasItems == true ? itemsControl.Items.Count : 0;

        var scale = Math.Clamp(ZoomScale, 0.25, 1.5);
        _itemW = Math.Max(16.0, ItemBaseWidth * scale);
        _itemH = Math.Max(16.0, ItemBaseHeight * scale);
        var gapX = Math.Max(0.0, ItemSpacingX);
        var gapY = Math.Max(0.0, ItemSpacingY);

        var availW = double.IsInfinity(availableSize.Width) || availableSize.Width <= 0
            ? Math.Max(_itemW, 800.0)
            : availableSize.Width;

        _cols = Math.Max(1, (int)Math.Floor((availW + gapX) / (_itemW + gapX)));
        var totalRows = itemCount == 0 ? 0 : (itemCount + _cols - 1) / _cols;
        var extentH = totalRows == 0 ? 0.0 : totalRows * _itemH + Math.Max(0, totalRows - 1) * gapY;

        var unboundedHeight = double.IsInfinity(availableSize.Height);
        var viewportH = unboundedHeight ? extentH : Math.Max(0.0, availableSize.Height);

        UpdateScrollInfo(new Size(availW, extentH), new Size(availW, viewportH));

        if (itemCount == 0 || generator is null)
        {
            CleanUpAllItems(generator);
            _firstRealizedIndex = -1;
            _lastRealizedIndex = -1;
            return new Size(availW, 0);
        }

        int firstIndex;
        int lastIndex;
        if (unboundedHeight || viewportH <= 0)
        {
            firstIndex = 0;
            lastIndex = itemCount - 1;
        }
        else
        {
            var rowStride = _itemH + gapY;
            var firstRow = Math.Max(0, (int)Math.Floor(_verticalOffset / rowStride) - 1);
            var lastRow = Math.Min(totalRows - 1, (int)Math.Floor((_verticalOffset + viewportH) / rowStride) + 1);
            firstIndex = firstRow * _cols;
            lastIndex = Math.Min(itemCount - 1, (lastRow + 1) * _cols - 1);
        }

        var startPos = generator.GeneratorPositionFromIndex(firstIndex);
        var childIndex = startPos.Offset == 0 ? startPos.Index : startPos.Index + 1;
        var slotSize = new Size(_itemW, _itemH);

        using (generator.StartAt(startPos, GeneratorDirection.Forward, true))
        {
            for (var itemIndex = firstIndex; itemIndex <= lastIndex; itemIndex++, childIndex++)
            {
                var child = generator.GenerateNext(out var newlyRealized) as UIElement;
                if (child is null) continue;

                // WPF 约定：从回收池复用的容器 GenerateNext 返回 newlyRealized == false；
                // 只要当前位置不是该容器，都必须插回 InternalChildren 并调用 PrepareItemContainer 重新绑定数据。
                if (newlyRealized || childIndex >= children.Count || !ReferenceEquals(children[childIndex], child))
                {
                    var existingIdx = children.IndexOf(child);
                    if (existingIdx >= 0)
                    {
                        RemoveInternalChildRange(existingIdx, 1);
                        if (existingIdx < childIndex) childIndex--;
                    }

                    if (childIndex >= children.Count)
                        AddInternalChild(child);
                    else
                        InsertInternalChild(childIndex, child);

                    generator.PrepareItemContainer(child);
                }

                child.Measure(slotSize);
            }
        }

        CleanUpOutsideRange(generator, firstIndex, lastIndex);

        _firstRealizedIndex = firstIndex;
        _lastRealizedIndex = lastIndex;
        if (firstIndex != _lastNotifiedFirst || lastIndex != _lastNotifiedLast)
        {
            _lastNotifiedFirst = firstIndex;
            _lastNotifiedLast = lastIndex;
            VisibleRangeChanged?.Invoke(firstIndex, lastIndex);
        }

        return new Size(availW, unboundedHeight ? extentH : Math.Min(availableSize.Height, extentH));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var children = InternalChildren;
        var generator = ItemContainerGenerator;
        var itemsControl = ItemsControl.GetItemsOwner(this);
        var itemCount = itemsControl?.HasItems == true ? itemsControl.Items.Count : 0;

        if (generator is null || itemCount == 0 || children.Count == 0)
            return finalSize;

        var gapX = Math.Max(0.0, ItemSpacingX);
        var gapY = Math.Max(0.0, ItemSpacingY);
        var cols = Math.Max(1, _cols);
        var rowStride = _itemH + gapY;
        var colStride = _itemW + gapX;

        for (var i = 0; i < children.Count; i++)
        {
            var child = children[i];
            var itemIndex = generator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            if (itemIndex < 0 || itemIndex >= itemCount) continue;

            var row = itemIndex / cols;
            var col = itemIndex % cols;
            var itemsInRow = Math.Min(cols, itemCount - row * cols);
            var rowTotalW = itemsInRow * _itemW + Math.Max(0, itemsInRow - 1) * gapX;
            var rowStartX = Math.Max(0.0, (finalSize.Width - rowTotalW) / 2.0);

            var x = rowStartX + col * colStride;
            var y = row * rowStride - _verticalOffset;
            child.Arrange(new Rect(x, y, _itemW, _itemH));
        }

        return finalSize;
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        base.OnItemsChanged(sender, args);

        switch (args.Action)
        {
            case NotifyCollectionChangedAction.Remove:
            case NotifyCollectionChangedAction.Replace:
            case NotifyCollectionChangedAction.Move:
                if (args.ItemUICount > 0 &&
                    args.Position.Index >= 0 &&
                    args.Position.Index + args.ItemUICount <= InternalChildren.Count)
                {
                    RemoveInternalChildRange(args.Position.Index, args.ItemUICount);
                }
                _lastNotifiedFirst = -1;
                _lastNotifiedLast = -1;
                break;

            case NotifyCollectionChangedAction.Reset:
                if (InternalChildren.Count > 0)
                    RemoveInternalChildRange(0, InternalChildren.Count);
                _verticalOffset = 0;
                _firstRealizedIndex = -1;
                _lastRealizedIndex = -1;
                _lastNotifiedFirst = -1;
                _lastNotifiedLast = -1;
                ScrollOwner?.InvalidateScrollInfo();
                break;

            case NotifyCollectionChangedAction.Add:
                _lastNotifiedFirst = -1;
                _lastNotifiedLast = -1;
                break;
        }
    }

    protected override void BringIndexIntoView(int index)
    {
        if (index < 0) return;

        var gapY = Math.Max(0.0, ItemSpacingY);
        var cols = Math.Max(1, _cols);
        var row = index / cols;
        var itemTop = row * (_itemH + gapY);
        var itemBottom = itemTop + _itemH;

        if (itemTop < _verticalOffset)
            SetVerticalOffset(itemTop);
        else if (_viewport.Height > 0 && itemBottom > _verticalOffset + _viewport.Height)
            SetVerticalOffset(itemBottom - _viewport.Height);
    }

    private void CleanUpAllItems(IItemContainerGenerator? generator)
    {
        var children = InternalChildren;
        if (children.Count == 0) return;

        if (generator is IRecyclingItemContainerGenerator recycling)
        {
            for (var i = children.Count - 1; i >= 0; i--)
            {
                var pos = new GeneratorPosition(i, 0);
                recycling.Recycle(pos, 1);
                RemoveInternalChildRange(i, 1);
            }
        }
        else if (generator is not null)
        {
            for (var i = children.Count - 1; i >= 0; i--)
            {
                var pos = new GeneratorPosition(i, 0);
                generator.Remove(pos, 1);
                RemoveInternalChildRange(i, 1);
            }
        }
        else
        {
            RemoveInternalChildRange(0, children.Count);
        }
    }

    private void CleanUpOutsideRange(IItemContainerGenerator generator, int minDesired, int maxDesired)
    {
        var children = InternalChildren;
        var recycling = generator as IRecyclingItemContainerGenerator;

        for (var i = children.Count - 1; i >= 0; i--)
        {
            var pos = new GeneratorPosition(i, 0);
            var itemIndex = generator.IndexFromGeneratorPosition(pos);
            if (itemIndex >= minDesired && itemIndex <= maxDesired) continue;

            if (itemIndex >= 0)
            {
                if (recycling is not null) recycling.Recycle(pos, 1);
                else generator.Remove(pos, 1);
            }

            RemoveInternalChildRange(i, 1);
        }
    }

    private void UpdateScrollInfo(Size extent, Size viewport)
    {
        var maxOffset = Math.Max(0.0, extent.Height - viewport.Height);
        var clampedOffset = Math.Clamp(_verticalOffset, 0.0, maxOffset);

        var changed =
            Math.Abs(_extent.Width - extent.Width) > 0.5 ||
            Math.Abs(_extent.Height - extent.Height) > 0.5 ||
            Math.Abs(_viewport.Width - viewport.Width) > 0.5 ||
            Math.Abs(_viewport.Height - viewport.Height) > 0.5 ||
            Math.Abs(_verticalOffset - clampedOffset) > 0.5;

        _extent = extent;
        _viewport = viewport;
        _verticalOffset = clampedOffset;

        if (changed)
            ScrollOwner?.InvalidateScrollInfo();
    }

    public void LineUp() => SetVerticalOffset(_verticalOffset - LineScrollDelta);
    public void LineDown() => SetVerticalOffset(_verticalOffset + LineScrollDelta);
    public void LineLeft() { }
    public void LineRight() { }
    public void PageUp() => SetVerticalOffset(_verticalOffset - Math.Max(LineScrollDelta, _viewport.Height));
    public void PageDown() => SetVerticalOffset(_verticalOffset + Math.Max(LineScrollDelta, _viewport.Height));
    public void PageLeft() { }
    public void PageRight() { }
    public void MouseWheelUp() => SetVerticalOffset(_verticalOffset - WheelScrollDelta);
    public void MouseWheelDown() => SetVerticalOffset(_verticalOffset + WheelScrollDelta);
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }
    public void SetHorizontalOffset(double offset) { }

    public void SetVerticalOffset(double offset)
    {
        var maxOffset = Math.Max(0.0, _extent.Height - _viewport.Height);
        var clamped = double.IsFinite(offset) ? Math.Clamp(offset, 0.0, maxOffset) : 0.0;
        if (Math.Abs(_verticalOffset - clamped) < 0.1) return;

        _verticalOffset = clamped;
        InvalidateMeasure();
        ScrollOwner?.InvalidateScrollInfo();
    }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        var generator = ItemContainerGenerator;
        if (generator is null) return rectangle;

        DependencyObject? current = visual;
        while (current is not null && !ReferenceEquals(VisualTreeHelper.GetParent(current), this))
            current = VisualTreeHelper.GetParent(current);

        if (current is UIElement container)
        {
            var childIdx = InternalChildren.IndexOf(container);
            if (childIdx >= 0)
            {
                var itemIndex = generator.IndexFromGeneratorPosition(new GeneratorPosition(childIdx, 0));
                if (itemIndex >= 0)
                    BringIndexIntoView(itemIndex);
            }
        }

        return rectangle;
    }
}
