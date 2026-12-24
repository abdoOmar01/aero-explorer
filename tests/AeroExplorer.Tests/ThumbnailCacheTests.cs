using AeroExplorer.Services;

namespace AeroExplorer.Tests;

public class ThumbnailCacheTests
{
    private sealed class Owner : IThumbnailOwner
    {
        public bool IsOnScreen { get; set; }
        public bool Released { get; private set; }
        public void ReleaseThumbnail() => Released = true;
    }

    [Fact]
    public void ReleasesTheOldestFirst()
    {
        var cache = new ThumbnailCache(2);
        Owner a = new(), b = new(), c = new();
        cache.LeftScreen(a);
        cache.LeftScreen(b);
        cache.LeftScreen(a); // seen again: now newer than b
        cache.LeftScreen(c);
        Assert.True(b.Released);
        Assert.False(a.Released || c.Released);
        Assert.Equal(2, cache.Count);
    }

    [Fact]
    public void NeverReleasesWhatIsBackOnScreen()
    {
        var cache = new ThumbnailCache(1);
        Owner a = new(), b = new();
        cache.LeftScreen(a);
        cache.Forget(a);
        cache.LeftScreen(b);
        Assert.False(a.Released);
    }
}
