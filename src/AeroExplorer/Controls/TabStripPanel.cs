using System.Windows;
using System.Windows.Controls;

namespace AeroExplorer.Controls;

/// <summary>
/// Lays tabs out side by side like a browser: each gets <see cref="MaxTabWidth"/> while there is room,
/// and they all shrink evenly (down to <see cref="MinTabWidth"/>) when there isn't.
/// </summary>
public sealed class TabStripPanel : Panel
{
    public static readonly DependencyProperty MaxTabWidthProperty = DependencyProperty.Register(
        nameof(MaxTabWidth), typeof(double), typeof(TabStripPanel),
        new FrameworkPropertyMetadata(220.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty MinTabWidthProperty = DependencyProperty.Register(
        nameof(MinTabWidth), typeof(double), typeof(TabStripPanel),
        new FrameworkPropertyMetadata(56.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double MaxTabWidth
    {
        get => (double)GetValue(MaxTabWidthProperty);
        set => SetValue(MaxTabWidthProperty, value);
    }

    public double MinTabWidth
    {
        get => (double)GetValue(MinTabWidthProperty);
        set => SetValue(MinTabWidthProperty, value);
    }

    private double TabWidth(double available)
    {
        int count = InternalChildren.Count;
        if (count == 0) return 0;
        double width = double.IsInfinity(available) ? MaxTabWidth : Math.Floor(available / count);
        return Math.Clamp(width, MinTabWidth, MaxTabWidth);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = TabWidth(availableSize.Width);
        double height = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(width, availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(width * InternalChildren.Count, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double width = TabWidth(finalSize.Width);
        double x = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Arrange(new Rect(x, 0, width, finalSize.Height));
            x += width;
        }
        return finalSize;
    }
}
