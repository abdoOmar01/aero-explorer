namespace AeroExplorer.ViewModels;

/// <summary>How the file list is shown. Saved as numbers in the settings: add new ones at the end.</summary>
public enum ViewMode
{
    Details,
    LargeIcons,
    ExtraLargeIcons,
    MediumIcons,
    SmallIcons,
    List,
}

/// <param name="ImageWidth">Room for the picture in a tile.</param>
/// <param name="ThumbnailSize">Size to load thumbnails at (0: just the small icon).</param>
/// <param name="FillsColumns">Items run top to bottom and the list scrolls sideways.</param>
/// <param name="IsDriveTile">The name goes beside the picture, with a bar of the space in use.</param>
public sealed record ViewInfo(ViewMode Mode, string Label, string IconKey, double TileWidth, double TileHeight,
    double ImageWidth = 0, double ImageHeight = 0, int ThumbnailSize = 0, bool FillsColumns = false, bool IsDriveTile = false)
{
    /// <summary>The name goes beside a small icon instead of below a picture.</summary>
    public bool IsCompact => ThumbnailSize == 0;
}

public static class ViewModes
{
    /// <summary>From smallest to largest, the order Ctrl+mouse wheel goes through.</summary>
    public static readonly IReadOnlyList<ViewInfo> All =
    [
        new(ViewMode.Details, "_Details", "IconDetails", 0, 0),
        new(ViewMode.List, "L_ist", "IconList", 240, 24, FillsColumns: true),
        new(ViewMode.SmallIcons, "_Small icons", "IconSmallIcons", 240, 24),
        new(ViewMode.MediumIcons, "_Medium icons", "IconMediumIcons", 96, 100, 80, 48, ThumbnailSize: 64),
        new(ViewMode.LargeIcons, "_Large icons", "IconLargeIcons", 112, 132, 96, 80, ThumbnailSize: 96),
        new(ViewMode.ExtraLargeIcons, "E_xtra large icons", "IconExtraLargeIcons", 272, 308, 256, 256, ThumbnailSize: 256),
    ];

    public static ViewInfo Info(ViewMode mode) => All.FirstOrDefault(v => v.Mode == mode) ?? All[0];

    /// <summary>The view on This PC: drives with a picture get wide tiles, with room for a bar of the space in use.</summary>
    public static ViewInfo ForDrives(ViewMode mode) => mode switch
    {
        ViewMode.MediumIcons => DriveTile(mode, 230, 72, 32),
        ViewMode.LargeIcons => DriveTile(mode, 280, 80, 48),
        ViewMode.ExtraLargeIcons => DriveTile(mode, 360, 100, 72),
        _ => Info(mode),
    };

    private static ViewInfo DriveTile(ViewMode mode, double width, double height, double image) =>
        Info(mode) with { TileWidth = width, TileHeight = height, ImageWidth = image, ImageHeight = image, IsDriveTile = true };

    /// <summary>The next larger (or smaller) view, or the same one at the end.</summary>
    public static ViewMode Step(ViewMode mode, int by) =>
        All[Math.Clamp(All.ToList().IndexOf(Info(mode)) + by, 0, All.Count - 1)].Mode;

    /// <summary>A view named on the command line: "details", "list", "small", "medium", "large" (or "icons"), "extralarge".</summary>
    public static ViewMode Parse(string text)
    {
        text = text.Replace(" ", "").Replace("-", "").ToLowerInvariant();
        if (text.StartsWith("icon")) return ViewMode.LargeIcons;
        if (text.Length == 0) return ViewMode.Details;
        return All.Select(v => v.Mode).FirstOrDefault(m => m.ToString().StartsWith(text, StringComparison.OrdinalIgnoreCase));
    }
}
