using System.IO;
using AeroExplorer.Services;
using AeroExplorer.ViewModels;

namespace AeroExplorer.Tests;

public class DriveTileTests
{
    [Theory]
    [InlineData(1000, 250, 0.75)]
    [InlineData(1000, 0, 1.0)]
    [InlineData(1000, 1200, 0.0)] // some network drives report more free space than they have
    [InlineData(0, 0, null)]
    public void UsedSpace(long total, long free, double? expected) => Assert.Equal(expected, FileSystemService.UsedFraction(total, free));

    [Fact]
    public void DrivesGetWiderTilesThatGrowWithTheView()
    {
        ViewMode[] pictures = [ViewMode.MediumIcons, ViewMode.LargeIcons, ViewMode.ExtraLargeIcons];
        var tiles = pictures.Select(ViewModes.ForDrives).ToList();
        Assert.All(tiles, t => Assert.True(t.IsDriveTile && t.TileWidth > 2 * t.TileHeight));
        Assert.Equal(pictures, tiles.Select(t => t.Mode));
        Assert.True(tiles[0].TileWidth < tiles[1].TileWidth && tiles[1].TileWidth < tiles[2].TileWidth);
        foreach (var mode in Enum.GetValues<ViewMode>().Except(pictures)) Assert.Same(ViewModes.Info(mode), ViewModes.ForDrives(mode));
    }

    [Fact]
    public void ListedDrivesKnowHowFullTheyAre()
    {
        var system = FileSystemService.EnumerateDrives().Single(d => Locations.Same(d.FullPath, Path.GetPathRoot(Environment.SystemDirectory)));
        Assert.InRange(system.UsedFraction!.Value, 0.0001, 1);
    }
}
