using AeroExplorer.ViewModels;

namespace AeroExplorer.Tests;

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
