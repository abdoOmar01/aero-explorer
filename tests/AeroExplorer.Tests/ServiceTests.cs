using System.IO;
using System.Windows;
using AeroExplorer.Services;
using AeroExplorer.ViewModels;
using AeroExplorer.Views;

namespace AeroExplorer.Tests;

public class NavigationHistoryTests
{
    private static NavigationHistory Visit(params string[] paths)
    {
        var history = new NavigationHistory();
        foreach (var path in paths) history.Commit(path, HistoryMode.New);
        return history;
    }

    [Fact]
    public void BackAndForwardRetraceTheSteps()
    {
        var h = Visit(@"C:\a", @"C:\b", @"C:\c");
        h.Commit(h.PeekBack()!, HistoryMode.Back);
        Assert.Equal(@"C:\b", h.Current);
        Assert.Equal(@"C:\c", h.PeekForward());
        h.Commit(@"C:\d", HistoryMode.New);
        Assert.False(h.CanGoForward);
        Assert.Equal(@"C:\b", h.PeekBack());
    }

    [Fact]
    public void DropNext_StepsOverAMissingFolder()
    {
        var h = Visit(@"C:\a", @"C:\gone", @"C:\c");
        h.DropNext(HistoryMode.Back);
        Assert.Equal(@"C:\a", h.PeekBack());
    }

    [Fact]
    public void DropNext_DoesntLeadBackToTheSameFolder()
    {
        var h = Visit(@"C:\a", @"C:\b", @"C:\gone", @"C:\b");
        h.DropNext(HistoryMode.Back);
        Assert.Equal(@"C:\a", h.PeekBack());
    }
}

public class DropRulesTests
{
    private const DragDropEffects All = DragDropEffects.Copy | DragDropEffects.Move;

    [Theory]
    [InlineData(@"C:\a\f.txt", @"C:\b", DragDropKeyStates.None, DragDropEffects.Move)]
    [InlineData(@"C:\a\f.txt", @"D:\b", DragDropKeyStates.None, DragDropEffects.Copy)]
    [InlineData(@"C:\a\f.txt", @"C:\b", DragDropKeyStates.ControlKey, DragDropEffects.Copy)]
    [InlineData(@"C:\a\f.txt", @"D:\b", DragDropKeyStates.ShiftKey, DragDropEffects.Move)]
    [InlineData(@"C:\a\f.txt", @"C:\a", DragDropKeyStates.None, DragDropEffects.None)]
    [InlineData(@"C:\a", @"C:\a\sub", DragDropKeyStates.None, DragDropEffects.None)]
    [InlineData(@"C:\a", @"C:\ab", DragDropKeyStates.None, DragDropEffects.Move)]
    [InlineData(@"C:\a", Locations.ThisPc, DragDropKeyStates.None, DragDropEffects.None)]
    public void FollowsExplorersRules(string source, string target, DragDropKeyStates keys, DragDropEffects expected) =>
        Assert.Equal(expected, DropRules.Decide([source], target, keys, All));
}

public class TypeAheadTests
{
    private static readonly string[] Names = ["apple", "banana", "blueberry", "cherry"];

    [Fact]
    public void RepeatingALetterCycles_AndAPrefixNarrows()
    {
        var typing = new TypeAhead();
        Assert.True(typing.TryFind("b", 4, i => Names[i], -1, out int match));
        Assert.Equal(1, match);
        typing.TryFind("b", 4, i => Names[i], match, out match);
        Assert.Equal(2, match);

        typing = new TypeAhead();
        typing.TryFind("b", 4, i => Names[i], -1, out match);
        typing.TryFind("l", 4, i => Names[i], match, out match);
        Assert.Equal(2, match);
    }

    [Fact]
    public void IgnoresControlCharactersAndALeadingSpace()
    {
        Assert.False(new TypeAhead().TryFind(" ", 4, i => Names[i], 0, out _));
        Assert.False(new TypeAhead().TryFind("\b", 4, i => Names[i], 0, out _));
    }
}

public class FormattingTests
{
    [Fact]
    public void NamesSortNaturally()
    {
        string[] names = ["file10", "file2", "File1"];
        Array.Sort(names, NaturalComparer.Instance);
        Assert.Equal(["File1", "file2", "file10"], names);
    }

    [Fact]
    public void SizesRoundLikeExplorer()
    {
        Assert.Equal("0 KB", Formatting.SizeInKb(0));
        Assert.Equal("1 KB", Formatting.SizeInKb(1));
        Assert.Equal("2 KB", Formatting.SizeInKb(1025));
        Assert.Equal("1 KB", Formatting.HumanSize(1024));
        Assert.Equal("5 bytes", Formatting.HumanSize(5));
    }
}

public class AppSettingsTests
{
    [Fact]
    public void RoundTrips()
    {
        using var temp = new TempFolder();
        string file = Path.Combine(temp.Path, "sub", "settings.json");
        new AppSettings { TabPaths = [@"C:\a", @"C:\b"], ViewMode = ViewMode.LargeIcons, SidebarWidth = 300 }.Save(file);
        var loaded = AppSettings.Load(file);
        Assert.Equal([@"C:\a", @"C:\b"], loaded.TabPaths);
        Assert.Equal(ViewMode.LargeIcons, loaded.ViewMode);
        Assert.Equal(300, loaded.SidebarWidth);
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!)); // no temporary file left behind
    }

    [Fact]
    public void ReadsSettingsFromTheFirstVersion()
    {
        using var temp = new TempFolder();
        string file = temp.File("settings.json", """{ "Left": 1, "Width": 900, "TabPaths": ["D:\\Games"], "ViewMode": 1, "GlassAmount": 0.4 }""");
        var loaded = AppSettings.Load(file);
        Assert.Equal(900, loaded.Width);
        Assert.Equal(ViewMode.LargeIcons, loaded.ViewMode);
        Assert.Equal([@"D:\Games"], loaded.TabPaths);
    }

    [Fact]
    public void DamagedSettingsStartFresh()
    {
        using var temp = new TempFolder();
        Assert.Equal(1120, AppSettings.Load(temp.File("settings.json", "{ \"Width\": ")).Width);
    }
}

public class ShortcutServiceTests
{
    [Fact]
    public async Task FindsTheFolderAShortcutPointsAt()
    {
        using var temp = new TempFolder();
        string target = temp.Folder("target"), text = temp.File("a.txt");
        string toFolder = Create("folder.lnk", target), toFile = Create("file.lnk", text);
        Assert.Equal(target, await ShortcutService.GetTargetFolderAsync(toFolder), ignoreCase: true);
        Assert.Null(await ShortcutService.GetTargetFolderAsync(toFile));
        Assert.Null(await ShortcutService.GetTargetFolderAsync(text));
        Assert.Null(await ShortcutService.GetTargetFolderAsync(temp.File("damaged.lnk")));

        string Create(string name, string to)
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            string path = Path.Combine(temp.Path, name);
            dynamic link = shell.CreateShortcut(path);
            link.TargetPath = to;
            link.Save();
            return path;
        }
    }
}
