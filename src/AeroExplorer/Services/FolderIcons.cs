using System.Windows;
using System.Windows.Media;

namespace AeroExplorer.Services;

/// <summary>
/// The app's own glossy folder icons (artwork in Themes/Folders.xaml), with emblems for the
/// well-known folders. Built once on the UI thread and frozen, so any thread can use them.
/// </summary>
public static class FolderIcons
{
    private static readonly Dictionary<string, string> SpecialFolders = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, (ImageSource Small, ImageSource Large)> Images = [];
    private static (ImageSource Small, ImageSource Large) _plain;

    public static void Initialize()
    {
        var resources = Application.Current.Resources;
        var smallBase = (Drawing)resources["FolderSmallBase"];
        var smallGloss = (Drawing)resources["FolderSmallGloss"];
        var largeBase = (Drawing)resources["FolderLargeBase"];
        var largeGloss = (Drawing)resources["FolderLargeGloss"];

        _plain = (Compose(smallBase, null, smallGloss, 0, 0, 0, glossOnTop: true), Compose(largeBase, null, largeGloss, 0, 0, 0, glossOnTop: true));

        foreach (var (name, path) in Locations.QuickAccessFolders())
        {
            if (resources[$"Emblem{name}"] is not Drawing emblem) continue;
            // Emblems are drawn on a 32 grid: about 11px on the small folder, 24px on the large one.
            // The large folder's glass front shines over its emblem; at 16px that would wash it out.
            Images[name] = (
                Compose(smallBase, emblem, smallGloss, 0.36, 2.25, 4.6, glossOnTop: false),
                Compose(largeBase, emblem, largeGloss, 0.75, 20, 28.5, glossOnTop: true));
            if (!string.IsNullOrEmpty(path)) SpecialFolders[Locations.Normalize(path)] = name;
        }
    }

    /// <summary>The folder icon for a path: an emblem for Desktop, Downloads etc., otherwise the plain folder.</summary>
    public static ImageSource Get(string path, bool large = false)
    {
        var pair = SpecialFolders.TryGetValue(path, out var name) && Images.TryGetValue(name, out var special) ? special : _plain;
        return large ? pair.Large : pair.Small;
    }

    public static ImageSource Plain(bool large = false) => large ? _plain.Large : _plain.Small;

    private static ImageSource Compose(Drawing folder, Drawing? emblem, Drawing gloss, double scale, double x, double y, bool glossOnTop)
    {
        var group = new DrawingGroup();
        group.Children.Add(folder);
        if (!glossOnTop) group.Children.Add(gloss);
        if (emblem != null)
        {
            var placed = new DrawingGroup { Transform = new MatrixTransform(scale, 0, 0, scale, x, y) };
            placed.Children.Add(emblem);
            group.Children.Add(placed);
        }
        if (glossOnTop) group.Children.Add(gloss);
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }
}
