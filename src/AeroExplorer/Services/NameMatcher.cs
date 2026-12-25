using System.IO.Enumeration;

namespace AeroExplorer.Services;

/// <summary>
/// Matches names against the search box. Plain text matches anywhere in the name; with * or ?
/// the pattern has to match the whole name ("*.txt", "report?.pdf").
/// </summary>
public sealed class NameMatcher(string query)
{
    private readonly string _query = query.Trim();
    private readonly bool _wildcards = query.AsSpan().ContainsAny('*', '?');

    public bool IsMatch(ReadOnlySpan<char> name) => _wildcards
        ? FileSystemName.MatchesSimpleExpression(_query, name, ignoreCase: true)
        : name.Contains(_query, StringComparison.CurrentCultureIgnoreCase);
}
