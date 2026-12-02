using PKForge.Domain;
using Xunit;

namespace PKForge.Domain.Tests;

/// <summary>The Poképark's sprite sheets: no Pokémon left a still picture for long, none of the
/// park's own thrown out for another screen's.</summary>
public sealed class ParkSpriteCacheTests
{
    [Fact]
    public void AFailedLoadIsTriedAgainSoonThenLessOften()
    {
        var cache = new ParkSpriteCache(10);
        Assert.True(cache.MayLoad("0025", 0));

        cache.Finished("0025", ok: false, 0);
        Assert.False(cache.MayLoad("0025", 19_999));
        Assert.True(cache.MayLoad("0025", 20_000));

        cache.Finished("0025", ok: false, 20_000);
        Assert.False(cache.MayLoad("0025", 79_999));
        Assert.True(cache.MayLoad("0025", 80_000));

        cache.Finished("0025", ok: false, 80_000);
        cache.Finished("0025", ok: false, 380_000);
        Assert.False(cache.MayLoad("0025", 679_999)); // every five minutes from now on
        Assert.True(cache.MayLoad("0025", 680_000));
    }

    [Fact]
    public void ASuccessClearsTheWait()
    {
        var cache = new ParkSpriteCache(10);
        cache.Finished("0025", ok: false, 0);
        cache.Finished("0025", ok: true, 30_000);
        cache.Finished("0025", ok: false, 40_000);
        Assert.True(cache.MayLoad("0025", 60_000)); // a first failure again: 20 s
    }

    [Fact]
    public void TheLeastRecentlyDrawnGoFirst()
    {
        var cache = new ParkSpriteCache(2);
        cache.Finished("a", true, 0);
        cache.Finished("b", true, 1);
        cache.Finished("c", true, 2);
        cache.Touch("a", 3); // drawn again: no longer the oldest

        Assert.Equal(["b"], cache.Evict(["a", "b", "c"]));
    }

    [Fact]
    public void PinnedSheetsAreNeverThrownOut()
    {
        var cache = new ParkSpriteCache(2);
        foreach (var (key, i) in new[] { "park1", "park2", "other1", "other2" }.Select((k, i) => (k, i))) cache.Finished(key, true, i);
        cache.Pin("park", ["park1", "park2"]);

        var gone = cache.Evict(["park1", "park2", "other1", "other2"]);

        Assert.Equal(["other1", "other2"], gone.OrderBy(k => k));
        cache.Unpin("park");
        Assert.Equal(["park1"], cache.Evict(["park1", "park2", "other1"]).Where(k => k.StartsWith("park")));
    }

    [Fact]
    public void UnderCapacityNothingGoes()
    {
        var cache = new ParkSpriteCache(5);
        Assert.Empty(cache.Evict(["a", "b"]));
    }
}
