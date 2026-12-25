using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace AeroExplorer.Controls;

/// <summary>
/// Soft hover effects: templates put the lit-up look in a layer of its own and set Fade.Shown on it,
/// which fades the layer in and out. With animations turned off in Windows it changes at once.
/// </summary>
public static class Fade
{
    private static readonly Duration In = TimeSpan.FromMilliseconds(120);
    private static readonly Duration Out = TimeSpan.FromMilliseconds(250);

    public static readonly DependencyProperty ShownProperty = DependencyProperty.RegisterAttached(
        "Shown", typeof(bool), typeof(Fade), new PropertyMetadata(false, OnShownChanged));

    public static bool GetShown(DependencyObject layer) => (bool)layer.GetValue(ShownProperty);
    public static void SetShown(DependencyObject layer, bool value) => layer.SetValue(ShownProperty, value);

    /// <summary>The colour a button's hover layer has, for styles that share a template.</summary>
    public static readonly DependencyProperty BrushProperty = DependencyProperty.RegisterAttached(
        "Brush", typeof(Brush), typeof(Fade));

    public static Brush? GetBrush(DependencyObject control) => (Brush?)control.GetValue(BrushProperty);
    public static void SetBrush(DependencyObject control, Brush? value) => control.SetValue(BrushProperty, value);

    private static void OnShownChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var layer = (UIElement)d;
        bool shown = (bool)e.NewValue;
        double to = shown ? 1 : 0;
        if (!SystemParameters.ClientAreaAnimation || !layer.IsVisible)
        {
            Finish();
            return;
        }
        // From wherever it is now, so moving the mouse in and out quickly doesn't make it jump.
        var fade = new DoubleAnimation(to, shown ? In : Out);
        fade.Completed += (_, _) =>
        {
            if (GetShown(layer) == shown) Finish();
        };
        layer.BeginAnimation(UIElement.OpacityProperty, fade);

        // A plain value, with no animation left attached.
        void Finish()
        {
            layer.Opacity = to;
            layer.BeginAnimation(UIElement.OpacityProperty, null);
        }
    }
}
