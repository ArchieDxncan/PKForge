using PKForge.Domain;
using PKForge.Infrastructure;
using Xunit;

namespace PKForge.Domain.Tests;

public sealed class IdentityTrailTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pkforge-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void EveryIdentityAlongATrailIsOnePokemon()
    {
        var trail = new IdentityTrail();
        // HOME's copy → the Bank → Emerald → back up to a Switch game: each step a new identity.
        trail.Link([("home", "bank"), ("bank", "emerald")]);
        trail.Link([("emerald", "switch")]);
        trail.Link([("someone-else", "their-copy")]);

        Assert.Equal(["bank", "emerald", "home", "switch"], trail.Group("emerald").Order(StringComparer.Ordinal));
        Assert.Equal(4, trail.Group("switch").Count);
        Assert.DoesNotContain("their-copy", trail.Group("home"));
        Assert.Equal(["unknown"], trail.Group("unknown"));
    }

    [Fact]
    public void TheTrailOnDiskSurvivesAReopenAndIgnoresRepeats()
    {
        var path = Path.Combine(_root, FileIdentityTrail.FileName);
        var trail = new FileIdentityTrail(path);
        trail.Link([("a", "b"), ("a", "b"), ("b", "a"), ("x", "x")]);
        trail.Link([("b", "c")]);

        var reopened = new FileIdentityTrail(path);
        Assert.Equal(2, reopened.Pairs.Count);
        Assert.Contains("c", reopened.Group("a"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
