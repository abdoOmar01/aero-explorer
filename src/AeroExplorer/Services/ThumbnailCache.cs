namespace AeroExplorer.Services;

/// <summary>Something holding a thumbnail that can be let go of and loaded again later.</summary>
public interface IThumbnailOwner
{
    bool IsOnScreen { get; }
    void ReleaseThumbnail();
}

/// <summary>
/// Keeps the thumbnails scrolled past most recently, and releases older ones, so scrolling through
/// a huge folder of pictures doesn't fill up memory. Ones on screen are never touched.
/// Used from the UI thread only.
/// </summary>
public sealed class ThumbnailCache(int capacity)
{
    private readonly LinkedList<IThumbnailOwner> _offScreen = new();
    private readonly Dictionary<IThumbnailOwner, LinkedListNode<IThumbnailOwner>> _nodes = [];

    public int Count => _nodes.Count;

    public void LeftScreen(IThumbnailOwner owner)
    {
        Forget(owner);
        _nodes[owner] = _offScreen.AddLast(owner);
        while (_nodes.Count > capacity)
        {
            var oldest = _offScreen.First!.Value;
            Forget(oldest);
            if (!oldest.IsOnScreen) oldest.ReleaseThumbnail();
        }
    }

    public void Forget(IThumbnailOwner owner)
    {
        if (_nodes.Remove(owner, out var node)) _offScreen.Remove(node);
    }
}
