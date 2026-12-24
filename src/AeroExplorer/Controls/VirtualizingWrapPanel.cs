using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace AeroExplorer.Controls;

/// <summary>
/// A wrap panel of equally sized tiles that only creates containers for the visible ones, so icon
/// views stay fast in folders with thousands of items. Tiles fill rows and scroll down, or (with
/// <see cref="FillsColumns"/>) fill columns and scroll sideways. A "line" is a row or a column.
/// </summary>
public class VirtualizingWrapPanel : VirtualizingPanel, IScrollInfo
{
    public static readonly DependencyProperty ItemWidthProperty = DependencyProperty.Register(
        nameof(ItemWidth), typeof(double), typeof(VirtualizingWrapPanel),
        new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ItemHeightProperty = DependencyProperty.Register(
        nameof(ItemHeight), typeof(double), typeof(VirtualizingWrapPanel),
        new FrameworkPropertyMetadata(120.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty FillsColumnsProperty = DependencyProperty.Register(
        nameof(FillsColumns), typeof(bool), typeof(VirtualizingWrapPanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure, (d, _) => ((VirtualizingWrapPanel)d)._offset = 0));

    private const double LineStep = 40;

    private Size _extent;
    private Size _viewport;
    private double _offset; // along the direction it scrolls in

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

    public bool FillsColumns
    {
        get => (bool)GetValue(FillsColumnsProperty);
        set => SetValue(FillsColumnsProperty, value);
    }

    /// <summary>Thickness of a line, in the direction the panel scrolls.</summary>
    private double LineSize => FillsColumns ? ItemWidth : ItemHeight;

    private double ViewportLength => FillsColumns ? _viewport.Width : _viewport.Height;

    private int ItemCount => ItemsControl.GetItemsOwner(this)?.Items.Count ?? 0;

    private int ItemsPerRow(double width) =>
        double.IsInfinity(width) || width <= 0 ? 1 : Math.Max(1, (int)(width / ItemWidth));

    private int ItemsPerLine(Size size)
    {
        if (!FillsColumns) return ItemsPerRow(size.Width);
        return double.IsInfinity(size.Height) || size.Height <= 0 ? 1 : Math.Max(1, (int)(size.Height / ItemHeight));
    }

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
        int perLine = ItemsPerLine(new Size(width, availableSize.Height));
        int lines = (count + perLine - 1) / perLine;
        double height = double.IsInfinity(availableSize.Height)
            ? (FillsColumns ? ItemHeight : lines * ItemHeight)
            : availableSize.Height;
        var extent = FillsColumns ? new Size(lines * ItemWidth, height) : new Size(width, lines * ItemHeight);
        UpdateScrollInfo(extent, new Size(width, height));

        int firstLine = (int)Math.Floor(_offset / LineSize);
        int lastLine = (int)Math.Ceiling((_offset + ViewportLength) / LineSize);
        int first = Math.Max(0, firstLine * perLine);
        int last = Math.Min(count - 1, (lastLine + 1) * perLine - 1); // one extra line of buffer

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

        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        IItemContainerGenerator generator = ItemContainerGenerator;
        int perLine = ItemsPerLine(finalSize);
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            int index = generator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            if (index < 0) continue;
            int line = index / perLine, place = index % perLine;
            InternalChildren[i].Arrange(FillsColumns
                ? new Rect(line * ItemWidth - _offset, place * ItemHeight, ItemWidth, ItemHeight)
                : new Rect(ColumnLeft(place, finalSize.Width), line * ItemHeight - _offset, ItemWidth, ItemHeight));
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
                _offset = 0;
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
        int perLine = ItemsPerLine(_viewport);
        if (count == 0 || rect.IsEmpty) yield break;

        const double inset = 4; // the tile's own margin doesn't count as touching it
        double start = FillsColumns ? rect.Left : rect.Top, end = FillsColumns ? rect.Right : rect.Bottom;
        int firstLine = Math.Max(0, (int)Math.Floor((start + inset) / LineSize));
        int lastLine = (int)Math.Floor((end - inset) / LineSize);

        for (int line = firstLine; line <= lastLine; line++)
        {
            for (int place = 0; place < perLine; place++)
            {
                double near = FillsColumns ? place * ItemHeight : ColumnLeft(place, _viewport.Width);
                double far = near + (FillsColumns ? ItemHeight : ItemWidth);
                if (far - inset < (FillsColumns ? rect.Top : rect.Left) || near + inset > (FillsColumns ? rect.Bottom : rect.Right)) continue;
                int index = line * perLine + place;
                if (index >= count) yield break;
                yield return index;
            }
        }
    }

    /// <summary>Where a key goes from an item (-1: no item yet), or null for keys that don't move.</summary>
    public int? IndexAfterKey(int index, Key key)
    {
        int count = ItemCount;
        if (count == 0) return null;
        int perLine = ItemsPerLine(_viewport);
        int page = Math.Max(1, (int)(ViewportLength / LineSize));
        var (previous, next, lineBack, lineOn) = FillsColumns
            ? (Key.Up, Key.Down, Key.Left, Key.Right)
            : (Key.Left, Key.Right, Key.Up, Key.Down);

        if (key == Key.End) return count - 1;
        if (key != Key.Home && key != Key.PageUp && key != Key.PageDown && key != previous && key != next && key != lineBack && key != lineOn) return null;
        if (key == Key.Home || index < 0) return 0;
        if (key == previous) return Math.Max(index - 1, 0);
        if (key == next) return Math.Min(index + 1, count - 1);

        int lines = key == lineBack ? -1 : key == lineOn ? 1 : key == Key.PageUp ? -page : page;
        int line = Math.Clamp(index / perLine + lines, 0, (count - 1) / perLine);
        // The last line can be shorter than the others.
        return Math.Min(line * perLine + index % perLine, count - 1);
    }

    /// <summary>The first item of the first line that is wholly in view.</summary>
    public int FirstVisibleIndex => Math.Min((int)Math.Ceiling(_offset / LineSize) * ItemsPerLine(_viewport), ItemCount - 1);

    /// <summary>Scrolls so an item's line comes first.</summary>
    public void ScrollToTop(int index) => SetOffset(index / ItemsPerLine(_viewport) * LineSize);

    protected override void BringIndexIntoView(int index) => ScrollLineIntoView(index / ItemsPerLine(_viewport));

    private void ScrollLineIntoView(int line)
    {
        double start = line * LineSize;
        double end = start + LineSize;
        if (start < _offset) SetOffset(start);
        else if (end > _offset + ViewportLength) SetOffset(Math.Min(start, end - ViewportLength));
    }

    // ---- IScrollInfo -------------------------------------------------------------------------

    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => FillsColumns ? _offset : 0;
    public double VerticalOffset => FillsColumns ? 0 : _offset;
    public ScrollViewer? ScrollOwner { get; set; }

    private void UpdateScrollInfo(Size extent, Size viewport)
    {
        bool changed = extent != _extent || viewport != _viewport;
        _extent = extent;
        _viewport = viewport;

        if (_offset > MaxOffset)
        {
            _offset = MaxOffset;
            changed = true;
        }
        if (changed) ScrollOwner?.InvalidateScrollInfo();
    }

    private double MaxOffset => Math.Max(0, FillsColumns ? _extent.Width - _viewport.Width : _extent.Height - _viewport.Height);

    private void SetOffset(double offset)
    {
        offset = Math.Clamp(offset, 0, MaxOffset);
        if (Math.Abs(offset - _offset) < 0.1) return;
        _offset = offset;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateMeasure();
    }

    public void SetVerticalOffset(double offset)
    {
        if (!FillsColumns) SetOffset(offset);
    }

    public void SetHorizontalOffset(double offset)
    {
        if (FillsColumns) SetOffset(offset);
    }

    public void LineUp() => SetVerticalOffset(_offset - LineStep);
    public void LineDown() => SetVerticalOffset(_offset + LineStep);
    public void PageUp() => SetVerticalOffset(_offset - ViewportHeight);
    public void PageDown() => SetVerticalOffset(_offset + ViewportHeight);
    public void LineLeft() => SetHorizontalOffset(_offset - LineStep);
    public void LineRight() => SetHorizontalOffset(_offset + LineStep);
    public void PageLeft() => SetHorizontalOffset(_offset - ViewportWidth);
    public void PageRight() => SetHorizontalOffset(_offset + ViewportWidth);

    // The wheel scrolls whichever way the tiles go. Sideways it moves a whole column at a time.
    private double WheelStep => FillsColumns ? ItemWidth : LineStep * 3;
    public void MouseWheelUp() => SetOffset(_offset - WheelStep);
    public void MouseWheelDown() => SetOffset(_offset + WheelStep);
    public void MouseWheelLeft() => LineLeft();
    public void MouseWheelRight() => LineRight();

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
                if (index >= 0) ScrollLineIntoView(index / ItemsPerLine(_viewport));
            }
        }
        return rectangle;
    }
}
