using AeroExplorer.ViewModels;

namespace AeroExplorer.Tests;

public class SidebarBubbleTests
{
    [Theory]
    [InlineData(600, 300, true)]
    [InlineData(446, 300, true)]
    [InlineData(445, 300, false)]
    [InlineData(300, 900, false)] // scrolls
    [InlineData(0, 0, false)] // not laid out yet
    public void OnlyShowWhereNoFolderIs(double viewport, double content, bool shown) =>
        Assert.Equal(shown, Views.NavigationPane.HasRoom(viewport, content, 146));
}

public class EmptyStateTests
{
    [Theory]
    [InlineData("", false, false, EmptyKind.Folder, "This folder is empty")]
    [InlineData("  ", false, false, EmptyKind.Folder, "This folder is empty")]
    [InlineData("", false, true, EmptyKind.Folder, "No drives found")]
    [InlineData("cat", true, false, EmptyKind.Searching, "Searching…")]
    [InlineData(" cat ", false, false, EmptyKind.NoMatches, "Nothing matches “cat”")]
    public void SaysWhy(string query, bool searching, bool thisPc, EmptyKind kind, string title)
    {
        var state = EmptyState.For(query, searching, thisPc);
        Assert.Equal((kind, title), (state.Kind, state.Title));
    }

    [Fact]
    public void WildcardsAreOnlySuggestedWhenNotUsedYet()
    {
        Assert.Contains("*", EmptyState.For("cat", false, false).Hint);
        Assert.DoesNotContain("*", EmptyState.For("*.cat", false, false).Hint);
    }
}
