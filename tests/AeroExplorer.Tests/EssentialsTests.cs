using System.IO;
using AeroExplorer.Services;
using AeroExplorer.ViewModels;

namespace AeroExplorer.Tests;

public class NameMatcherTests
{
    [Theory]
    [InlineData("port", "Report.pdf", true)]
    [InlineData("*.txt", "notes.TXT", true)]
    [InlineData("*.txt", "notes.txt.bak", false)]
    [InlineData("report?.pdf", "report1.pdf", true)]
    [InlineData("report?.pdf", "report.pdf", false)]
    [InlineData("report?.pdf", "my report1.pdf", false)]
    [InlineData("rep*", "report.pdf", true)]
    [InlineData(" *.pdf ", "a.pdf", true)]
    [InlineData("a.b", "axb", false)]
    public void Matches(string query, string name, bool expected) => Assert.Equal(expected, new NameMatcher(query).IsMatch(name));

    [Fact]
    public async Task SubfolderSearchUsesWildcards()
    {
        using var temp = new TempFolder();
        string sub = temp.Folder("sub");
        foreach (var name in new[] { "a.txt", "b.txt.bak", "c.md" }) File.WriteAllText(Path.Combine(sub, name), "x");
        var found = new List<string>();
        await FileSearchService.SearchAsync(temp.Path, "*.txt", showHidden: false, batch => found.AddRange(batch.Select(f => f.Name)), default);
        Assert.Equal(["a.txt"], found);
    }
}

public class ProtectedFilesTests
{
    [Fact]
    public async Task StayHiddenEvenWithHiddenItemsOn()
    {
        using var temp = new TempFolder();
        temp.File("normal.txt");
        File.SetAttributes(temp.File("hidden.txt"), FileAttributes.Hidden);
        File.SetAttributes(temp.File("desktop.ini"), FileAttributes.Hidden | FileAttributes.System);
        string secret = temp.Folder("secret");
        File.WriteAllText(Path.Combine(secret, "inside.txt"), "x");
        File.SetAttributes(secret, FileAttributes.Hidden | FileAttributes.System);

        var shown = await FileSystemService.EnumerateAsync(temp.Path, showHidden: true, default);
        Assert.Equal(["hidden.txt", "normal.txt"], shown.Select(f => f.Name).Order());
        Assert.Empty(FileSystemService.GetSubfolders(temp.Path, showHidden: true));
        var found = new List<string>();
        await FileSearchService.SearchAsync(temp.Path, "*.*", showHidden: true, batch => found.AddRange(batch.Select(f => f.Name)), default);
        Assert.DoesNotContain("inside.txt", found);
        foreach (var path in Directory.GetFileSystemEntries(temp.Path)) File.SetAttributes(path, FileAttributes.Normal);
    }
}

public class FolderViewStoreTests
{
    [Fact]
    public void KeepsTheMostRecentlyUsed()
    {
        var store = new FolderViewStore();
        for (int i = 0; i < FolderViewStore.MaxFolders; i++) store.Set(new($@"C:\{i}", ViewMode.Details, SortColumn.Size, false));
        Assert.NotNull(store.Get(@"c:\0")); // used again, so no longer the oldest
        store.Set(new(@"C:\new", ViewMode.LargeIcons, SortColumn.Name, true));
        Assert.NotNull(store.Get(@"C:\0"));
        Assert.Null(store.Get(@"C:\1"));
        Assert.Equal(FolderViewStore.MaxFolders, store.ToList().Count);
    }

    [Fact]
    public void SurvivesTheSettingsFile()
    {
        using var temp = new TempFolder();
        string file = Path.Combine(temp.Path, "settings.json");
        var view = new FolderView(@"C:\a", ViewMode.LargeIcons, SortColumn.Modified, false);
        new AppSettings { FolderViews = [view], PinnedFolders = [@"C:\p"], ColumnWidths = new() { ["Name"] = 200 } }.Save(file);
        var loaded = AppSettings.Load(file);
        Assert.Equal(view, new FolderViewStore(loaded.FolderViews).Get(@"C:\A"));
        Assert.Equal([@"C:\p"], loaded.PinnedFolders);
        Assert.Equal(200, loaded.ColumnWidths!["Name"]);
    }

    [Fact]
    public void IgnoresDamagedEntries() =>
        Assert.Empty(new FolderViewStore([new("", ViewMode.Details, SortColumn.Name, true), new(@"C:\a", (ViewMode)9, SortColumn.Name, true)]).ToList());
}

public class PinnedFoldersTests
{
    private static PinnedFolders Create(params string[]? saved) => new(saved, () => [@"C:\Desktop", @"C:\Music"]);

    [Fact]
    public void UsesTheDefaultsUntilChanged()
    {
        var pins = new PinnedFolders(null, () => [@"C:\Desktop", @"C:\Music"]);
        Assert.Null(pins.Custom);
        int changes = 0;
        pins.Changed += () => changes++;
        pins.Pin([@"C:\Desktop\"]); // already there
        Assert.Equal(0, changes);
        pins.Pin([@"D:\Work", Locations.ThisPc]);
        Assert.Equal(1, changes);
        Assert.Equal([@"C:\Desktop", @"C:\Music", @"D:\Work"], pins.Custom);
    }

    [Fact]
    public void MovesAndUnpins()
    {
        var pins = Create(@"C:\a", @"C:\b", @"C:\c");
        Assert.False(pins.CanMove(@"C:\a", -1));
        Assert.False(pins.CanMove(@"C:\c", +1));
        pins.Move(@"C:\c", -1);
        Assert.Equal([@"C:\a", @"C:\c", @"C:\b"], pins.Paths);
        pins.Unpin([@"c:\A"]);
        Assert.False(pins.Contains(@"C:\a"));
    }

    [Fact]
    public void AnEmptyListStaysEmpty()
    {
        var pins = Create(@"C:\a");
        pins.Unpin([@"C:\a"]);
        Assert.Empty(pins.Custom!);
        Assert.Empty(Create([]).Paths);
    }
}

public class NewFileTemplateTests
{
    [Fact]
    public void CreatesFilesUnderFreeNames()
    {
        using var temp = new TempFolder();
        Assert.Equal("New Text Document.txt", Path.GetFileName(NewFileTemplates.Text.CreateIn(temp.Path)));
        Assert.Equal("New Text Document (2).txt", Path.GetFileName(NewFileTemplates.Text.CreateIn(temp.Path)));
    }

    [Fact]
    public void CopiesTemplatesAndContent()
    {
        using var temp = new TempFolder();
        string template = temp.File("template.xyz", "from template");
        File.SetAttributes(template, FileAttributes.ReadOnly);
        string made = new NewFileTemplate("XYZ: file", ".xyz", TemplateFile: template).CreateIn(temp.Path);
        Assert.Equal("from template", File.ReadAllText(made));
        Assert.False(File.GetAttributes(made).HasFlag(FileAttributes.ReadOnly));
        Assert.Equal([1, 2], File.ReadAllBytes(new NewFileTemplate("Data", ".bin", Content: [1, 2]).CreateIn(temp.Path)));
        File.SetAttributes(template, FileAttributes.Normal);
    }

    [Fact]
    public async Task ReadsWhatWindowsHasRegistered()
    {
        var all = await NewFileTemplates.LoadAsync();
        Assert.Equal(NewFileTemplates.Text, all[0]);
        Assert.Equal(all.Count, all.Select(t => t.TypeName).Distinct().Count());
        Assert.All(all, t => Assert.True(t.TemplateFile == null || File.Exists(t.TemplateFile)));
    }
}
