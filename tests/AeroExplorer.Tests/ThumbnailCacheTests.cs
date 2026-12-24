using AeroExplorer.Services;

namespace AeroExplorer.Tests;

public class ThumbnailCacheTests
{
    private sealed class Owner : IThumbnailOwner
    {
        public bool IsOnScreen { get; set; }
        public long ThumbnailPixels { get; init; } = 100;
        public bool Released { get; private set; }
        public void ReleaseThumbnail() => Released = true;
    }

    [Fact]
    public void ReleasesTheOldestFirst()
    {
        var cache = new ThumbnailCache(200);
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
    public void LargeOnesTakeMoreRoom()
    {
        var cache = new ThumbnailCache(1000);
        var small = Enumerable.Range(0, 5).Select(_ => new Owner()).ToList();
        foreach (var owner in small) cache.LeftScreen(owner);
        cache.LeftScreen(new Owner { ThumbnailPixels = 800 });
        Assert.Equal([true, true, true, false, false], small.Select(o => o.Released));
        var huge = new Owner { ThumbnailPixels = 5000 }; // more than there's room for
        cache.LeftScreen(huge);
        Assert.True(huge.Released);
        Assert.Equal(0, cache.Count);
        cache.LeftScreen(new Owner());
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void NeverReleasesWhatIsBackOnScreen()
    {
        var cache = new ThumbnailCache(100);
        Owner a = new(), b = new();
        cache.LeftScreen(a);
        cache.Forget(a);
        cache.LeftScreen(b);
        Assert.False(a.Released);
    }
}
