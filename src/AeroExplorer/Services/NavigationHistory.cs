namespace AeroExplorer.Services;

public enum HistoryMode
{
    New,
    Back,
    Forward,
}

/// <summary>Back/forward stacks. Callers peek a target, load it, and only commit on success.</summary>
public sealed class NavigationHistory
{
    private readonly Stack<string> _back = new();
    private readonly Stack<string> _forward = new();

    public string? Current { get; private set; }
    public bool CanGoBack => _back.Count > 0;
    public bool CanGoForward => _forward.Count > 0;

    public string? PeekBack() => _back.Count > 0 ? _back.Peek() : null;
    public string? PeekForward() => _forward.Count > 0 ? _forward.Peek() : null;

    /// <summary>
    /// Forgets the next Back (or Forward) entry because its folder is gone, along with any entries
    /// that would then lead to the folder already being shown.
    /// </summary>
    public void DropNext(HistoryMode mode)
    {
        var stack = mode == HistoryMode.Back ? _back : _forward;
        if (stack.Count > 0) stack.Pop();
        while (stack.Count > 0 && Locations.Same(stack.Peek(), Current)) stack.Pop();
    }

    public void Commit(string path, HistoryMode mode)
    {
        switch (mode)
        {
            case HistoryMode.Back when _back.Count > 0:
                if (Current != null) _forward.Push(Current);
                _back.Pop();
                break;
            case HistoryMode.Forward when _forward.Count > 0:
                if (Current != null) _back.Push(Current);
                _forward.Pop();
                break;
            default:
                if (Current != null && Locations.Same(Current, path)) return;
                if (Current != null) _back.Push(Current);
                _forward.Clear();
                break;
        }
        Current = path;
    }
}
