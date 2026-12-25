using System.IO;
using AeroExplorer.Services;

namespace AeroExplorer.Tests;

public class LocationsTests
{
    [Theory]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"C:", @"C:\")]
    [InlineData(@"C:\Users\", @"C:\Users")]
    [InlineData(@"\\server\share\", @"\\server\share")]
    public void Normalize_KeepsTheBackslashOnlyOnDrives(string input, string expected) =>
        Assert.Equal(expected, Locations.Normalize(input));

    [Fact]
    public void Resolve_UnderstandsTypedInput()
    {
        Assert.Equal(@"C:\", Locations.Resolve("c:")?.ToUpperInvariant());
        Assert.Equal(Locations.ThisPc, Locations.Resolve("this pc"));
        Assert.Equal(Locations.Normalize(Environment.GetEnvironmentVariable("SystemRoot")!), Locations.Resolve("%SystemRoot%"));
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Locations.Resolve("~"));
        Assert.Null(Locations.Resolve("no such thing"));
        Assert.Null(Locations.Resolve("  "));
    }

    [Fact]
    public void RealPathsAreNeverExpanded()
    {
        using var temp = new TempFolder();
        string odd = temp.Folder("%USERNAME%");
        Assert.Equal(odd, Locations.FromPath(odd));
        Assert.Equal(odd, Locations.Resolve(odd));
    }

    [Fact]
    public void ResolveArgument_HandlesRelativePathsAndFiles()
    {
        using var temp = new TempFolder();
        string sub = temp.Folder("sub"), file = temp.File("a.txt");
        Assert.Equal(temp.Path, Locations.ResolveArgument(".", temp.Path));
        Assert.Equal(sub, Locations.ResolveArgument("sub", temp.Path));
        Assert.Equal(temp.Path, Locations.ResolveArgument("..", sub));
        Assert.Equal(file, Locations.ResolveArgument("a.txt", temp.Path));
        Assert.Equal(Locations.ThisPc, Locations.ResolveArgument("This PC", temp.Path));
        Assert.Equal("missing", Locations.ResolveArgument("missing", temp.Path));
    }

    [Theory]
    [InlineData(@"C:\Users\Me", @"C:\Users")]
    [InlineData(@"C:\Users", @"C:\")]
    [InlineData(@"C:\", Locations.ThisPc)]
    [InlineData(@"\\server\share", Locations.ThisPc)]
    [InlineData(Locations.ThisPc, null)]
    public void GetParent_EndsAtThisPc(string path, string? expected) => Assert.Equal(expected, Locations.GetParent(path));
}
