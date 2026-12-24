using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace AeroExplorer.Controls;

/// <summary>
/// A wrap panel of equally sized tiles that only creates containers for visible rows,
/// so the Large icons view stays fast in folders with thousands of items.
/// </summary>
public class VirtualizingWrapPanel : VirtualizingPanel, IScrollInfo
{
    public static readonly DependencyProperty ItemWidthProperty = DependencyProperty.Register(
        nameof(ItemWidth), typeof(double), typeof(VirtualizingWrapPanel),
        new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ItemHeightProperty = DependencyProperty.Register(
        nameof(ItemHeight), typeof(double), typeof(VirtualizingWrapPanel),
        new FrameworkPropertyMetadata(120.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    private const double LineStep = 40;

    private Size _extent;
    private Size _viewport;
    private Point _offset;

    public double ItemWidth
    {
        get => (double)GetValue(ItemWidthProperty);
        set => SetValue(ItemWidthProperty, value);
    }

    public double ItemHeight
    {
        get => (double)GetValue(ItemHeightProperty);
        set => SetValue(ItemHeightProperty, value);
    }

    private int ItemCount => ItemsControl.GetItemsOwner(this)?.Items.Count ?? 0;

    private int ItemsPerRow(double width) =>
        double.IsInfinity(width) || width <= 0 ? 1 : Math.Max(1, (int)(width / ItemWidth));

    /// <summary>
    /// Distance between column starts. Like Explorer, the width left over after the last whole
    /// column is shared out between the columns instead of sitting empty on the right.
    /// </summary>
    private double ColumnPitch(double width)
    {
        int perRow = ItemsPerRow(width);
        return perRow > 1 && !double.IsInfinity(width) ? Math.Max(ItemWidth, width / perRow) : ItemWidth;
    }

    /// <summary>Left edge of a column's tile (the tile is centred in its share of the width).</summary>
    private double ColumnLeft(int column, double width)
    {
        double pitch = ColumnPitch(width);
        return column * pitch + (pitch - ItemWidth) / 2;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        UIElementCollection children = InternalChildren; // also makes sure the generator exists
        IItemContainerGenerator generator = ItemContainerGenerator;

        int count = ItemCount;
        double width = double.IsInfinity(availableSize.Width) ? ItemWidth : availableSize.Width;
        int perRow = ItemsPerRow(width);
        int rows = (count + perRow - 1) / perRow;
        var extent = new Size(width, rows * ItemHeight);
        var viewport = new Size(width, double.IsInfinity(availableSize.Height) ? extent.Height : availableSize.Height);
        UpdateScrollInfo(extent, viewport);

        int firstRow = (int)Math.Floor(_offset.Y / ItemHeight);
        int lastRow = (int)Math.Ceiling((_offset.Y + _viewport.Height) / ItemHeight);
        int first = Math.Max(0, firstRow * perRow);
        int last = Math.Min(count - 1, (lastRow + 1) * perRow - 1); // one extra row of buffer

        TellItems(first, last);
        if (count > 0 && first <= last)
        {
            GeneratorPosition start = generator.GeneratorPositionFromIndex(first);
            int childIndex = start.Offset == 0 ? start.Index : start.Index + 1;
            using (generator.StartAt(start, GeneratorDirection.Forward, true))
            {
                for (int i = first; i <= last; i++, childIndex++)
                {
                    if (generator.GenerateNext(out bool isNew) is not UIElement child) break;
                    if (isNew)
                    {
                        if (childIndex >= children.Count) AddInternalChild(child);
                        else InsertInternalChild(childIndex, child);
                        generator.PrepareItemContainer(child);
                    }
                    child.Measure(new Size(ItemWidth, ItemHeight));
                }
            }
        }

        CleanUpItems(first, last);

        return new Size(
            double.IsInfinity(availableSize.Width) ? width : availableSize.Width,
            double.IsInfinity(availableSize.Height) ? extent.Height : availableSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        IItemContainerGenerator generator = ItemContainerGenerator;
        int perRow = ItemsPerRow(finalSize.Width);
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            int index = generator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            if (index < 0) continue;
            int row = index / perRow;
            int column = index % perRow;
            InternalChildren[i].Arrange(new Rect(ColumnLeft(column, finalSize.Width), row * ItemHeight - _offset.Y, ItemWidth, ItemHeight));
        }
        return finalSize;
    }

    private HashSet<IVirtualizedItem> _onScreen = [];

    /// <summary>Lets the items that came into view, and those that left it, know.</summary>
    private void TellItems(int first, int last)
    {
        var items = ItemsControl.GetItemsOwner(this)?.Items;
        var now = new HashSet<IVirtualizedItem>();
        for (int i = first; items != null && i <= last && i < items.Count; i++)
        {
            if (items[i] is IVirtualizedItem item) now.Add(item);
        }
        foreach (var item in _onScreen)
        {
            if (!now.Contains(item)) item.OnVirtualized();
        }
        foreach (var item in now)
        {
            if (!_onScreen.Contains(item)) item.OnRealized();
        }
        _onScreen = now;
    }

    private void CleanUpItems(int first, int last)
    {
        UIElementCollection children = InternalChildren;
        IItemContainerGenerator generator = ItemContainerGenerator;
        for (int i = children.Count - 1; i >= 0; i--)
        {
            var position = new GeneratorPosition(i, 0);
            int index = generator.IndexFromGeneratorPosition(position);
            if (index >= first && index <= last) continue;
            if (index >= 0 && children[i].IsKeyboardFocusWithin) continue; // keep the focused tile alive
            generator.Remove(position, 1);
            RemoveInternalChildRange(i, 1);
        }
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        switch (args.Action)
        {
            case NotifyCollectionChangedAction.Remove:
            case NotifyCollectionChangedAction.Replace:
            case NotifyCollectionChangedAction.Move:
                RemoveInternalChildRange(args.Position.Index, args.ItemUICount);
                break;
            case NotifyCollectionChangedAction.Reset:
                _offset = new Point();
                break;
        }
        base.OnItemsChanged(sender, args);
    }

    /// <summary>
    /// Indices of the tiles a rectangle (in content coordinates, scroll offset included) touches,
    /// whether or not their containers currently exist.
    /// </summary>
    public IEnumerable<int> GetIndicesInRect(Rect rect)
    {
        int count = ItemCount;
        int perRow = ItemsPerRow(_viewport.Width);
        if (count == 0 || rect.IsEmpty) yield break;

        const double inset = 4; // the tile's own margin doesn't count as touching it
        int firstRow = Math.Max(0, (int)Math.Floor((rect.Top + inset) / ItemHeight));
        int lastRow = (int)Math.Floor((rect.Bottom - inset) / ItemHeight);

        for (int row = firstRow; row <= lastRow; row++)
        {
            for (int column = 0; column < perRow; column++)
            {
                double left = ColumnLeft(column, _viewport.Width);
                if (left + ItemWidth - inset < rect.Left || left + inset > rect.Right) continue;
                int index = row * perRow + column;
                if (index >= count) yield break;
                yield return index;
            }
        }
    }

    protected override void BringIndexIntoView(int index)
    {
        int perRow = ItemsPerRow(_viewport.Width);
        ScrollRowIntoView(index / perRow);
    }

    private void ScrollRowIntoView(int row)
    {
        double top = row * ItemHeight;
        double bottom = top + ItemHeight;
        if (top < _offset.Y) SetVerticalOffset(top);
        else if (bottom > _offset.Y + _viewport.Height) SetVerticalOffset(bottom - _viewport.Height);
    }

    // ---- IScrollInfo -------------------------------------------------------------------------

    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => 0;
    public double VerticalOffset => _offset.Y;
    public ScrollViewer? ScrollOwner { get; set; }

    private void UpdateScrollInfo(Size extent, Size viewport)
    {
        bool changed = extent != _extent || viewport != _viewport;
        _extent = extent;
        _viewport = viewport;

        double maxOffset = Math.Max(0, _extent.Height - _viewport.Height);
        if (_offset.Y > maxOffset)
        {
            _offset.Y = maxOffset;
            changed = true;
        }
        if (changed) ScrollOwner?.InvalidateScrollInfo();
    }

    public void SetVerticalOffset(double offset)
    {
        offset = Math.Max(0, Math.Min(offset, Math.Max(0, _extent.Height - _viewport.Height)));
        if (Math.Abs(offset - _offset.Y) < 0.1) return;
        _offset.Y = offset;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateMeasure();
    }

    public void SetHorizontalOffset(double offset) { }

    public void LineUp() => SetVerticalOffset(VerticalOffset - LineStep);
    public void LineDown() => SetVerticalOffset(VerticalOffset + LineStep);
    public void PageUp() => SetVerticalOffset(VerticalOffset - ViewportHeight);
    public void PageDown() => SetVerticalOffset(VerticalOffset + ViewportHeight);
    public void MouseWheelUp() => SetVerticalOffset(VerticalOffset - LineStep * 3);
    public void MouseWheelDown() => SetVerticalOffset(VerticalOffset + LineStep * 3);
    public void LineLeft() { }
    public void LineRight() { }
    public void PageLeft() { }
    public void PageRight() { }
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        DependencyObject? current = visual;
        while (current != null && VisualTreeHelper.GetParent(current) != this)
            current = VisualTreeHelper.GetParent(current);

        if (current is UIElement child)
        {
            int childIndex = InternalChildren.IndexOf(child);
            if (childIndex >= 0)
            {
                int index = ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(childIndex, 0));
                if (index >= 0) ScrollRowIntoView(index / ItemsPerRow(_viewport.Width));
            }
        }
        return rectangle;
    }
}
