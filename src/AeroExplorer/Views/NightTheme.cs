using System.Windows;

namespace AeroExplorer.Views;

/// <summary>
/// The "Night sky" setting. Themes/Night.xaml is laid over the normal colours, and everything
/// bound to them with DynamicResource follows at once, in every open window.
/// </summary>
public static class NightTheme
{
    private static ResourceDictionary? _night;

    public static void Apply(bool on)
    {
        // The last merged dictionary wins.
        var merged = Application.Current.Resources.MergedDictionaries;
        _night ??= on ? new ResourceDictionary { Source = new Uri("/AeroExplorer;component/Themes/Night.xaml", UriKind.Relative) } : null;
        if (_night == null || merged.Contains(_night) == on) return;
        if (on) merged.Add(_night);
        else merged.Remove(_night);
    }
}
