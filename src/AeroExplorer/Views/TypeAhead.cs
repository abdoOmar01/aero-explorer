namespace AeroExplorer.Views;

/// <summary>
/// Explorer's "type a name to jump to it": typed characters build a prefix (reset after a
/// second of no typing) and the next name starting with it gets selected. Typing the same
/// letter again moves on to the next name starting with that letter.
/// </summary>
public sealed class TypeAhead
{
    private static readonly TimeSpan ResetAfter = TimeSpan.FromSeconds(1);

    private string _typed = "";
    private DateTime _lastKey;

    /// <summary>
    /// Feeds typed text. Returns false if it isn't for type-ahead (control characters, or a space
    /// with nothing typed yet). Otherwise <paramref name="match"/> is the index to select, or -1.
    /// </summary>
    public bool TryFind(string text, int count, Func<int, string> nameAt, int current, out int match)
    {
        match = -1;
        if (string.IsNullOrEmpty(text) || text.Any(char.IsControl)) return false;

        var now = DateTime.UtcNow;
        if (now - _lastKey > ResetAfter) _typed = "";
        if (_typed.Length == 0 && text == " ") return false;
        _lastKey = now;
        _typed += text;
        if (count == 0) return true;

        // "f", "ff", "fff"... cycles through the names starting with "f".
        bool sameLetter = _typed.All(c => char.ToUpperInvariant(c) == char.ToUpperInvariant(_typed[0]));
        string prefix = sameLetter ? _typed[..1] : _typed;
        // A new letter moves past the current item; a longer prefix may still match it.
        int start = sameLetter ? current + 1 : Math.Max(current, 0);

        for (int i = 0; i < count; i++)
        {
            int index = ((start % count) + count + i) % count;
            if (nameAt(index).StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase))
            {
                match = index;
                break;
            }
        }
        return true;
    }
}
