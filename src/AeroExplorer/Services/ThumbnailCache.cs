namespace AeroExplorer.Services;

/// <summary>Something holding a thumbnail that can be let go of and loaded again later.</summary>
public interface IThumbnailOwner
{
    bool IsOnScreen { get; }

    /// <summary>How many pixels the thumbnail takes up.</summary>
    long ThumbnailPixels { get; }
    void ReleaseThumbnail();
}

/// <summary>
/// Keeps the thumbnails scrolled past most recently, and releases older ones, so scrolling through
/// a huge folder of pictures doesn't fill up memory. Ones on screen are never touched.
/// Used from the UI thread only.
/// </summary>
/// <param name="capacity">How many pixels to keep: a few hundred large thumbnails take the room of thousands of small ones.</param>
public sealed class ThumbnailCache(long capacity)
{
    private readonly LinkedList<(IThumbnailOwner Owner, long Pixels)> _offScreen = new();
    private readonly Dictionary<IThumbnailOwner, LinkedListNode<(IThumbnailOwner Owner, long Pixels)>> _nodes = [];
    private long _pixels;

    public int Count => _nodes.Count;

    public void LeftScreen(IThumbnailOwner owner)
    {
        Forget(owner);
        long pixels = owner.ThumbnailPixels;
        _nodes[owner] = _offScreen.AddLast((owner, pixels));
        _pixels += pixels;
        while (_pixels > capacity && _offScreen.First != null)
        {
            var oldest = _offScreen.First.Value.Owner;
            Forget(oldest);
            if (!oldest.IsOnScreen) oldest.ReleaseThumbnail();
        }
    }

    public void Forget(IThumbnailOwner owner)
    {
        if (!_nodes.Remove(owner, out var node)) return;
        _offScreen.Remove(node);
        _pixels -= node.Value.Pixels;
    }
}
