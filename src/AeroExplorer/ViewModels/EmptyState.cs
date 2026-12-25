namespace AeroExplorer.ViewModels;

public enum EmptyKind
{
    Folder,
    Searching,
    NoMatches,
}

/// <summary>What to say when a tab has nothing to list.</summary>
public sealed record EmptyState(EmptyKind Kind, string Title, string Hint = "")
{
    public static EmptyState For(string query, bool isSearching, bool isThisPc)
    {
        query = query.Trim();
        if (isSearching) return new(EmptyKind.Searching, "Searching…");
        if (query.Length > 0)
        {
            return new(EmptyKind.NoMatches, $"Nothing matches “{query}”", query.IndexOfAny(['*', '?']) >= 0
                ? "Check the spelling, or try a shorter search."
                : "Check the spelling, or use * for any letters, like *.txt");
        }
        return isThisPc ? new(EmptyKind.Folder, "No drives found") : new(EmptyKind.Folder, "This folder is empty", "Drop files here, or make something new.");
    }
}
