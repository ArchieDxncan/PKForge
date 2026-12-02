using PKHeX.Core;
using Xunit;

namespace PKForge.Engine.Tests;

/// <summary>When a save was last saved in game, by the game's own clock: what Home's tiles show.</summary>
public sealed class LastSavedInGameTests
{
    [Fact]
    public void AnXYSaveGivesItsInGameSaveTime()
    {
        var xy = (SAV6XY)BlankSaveFile.Get(GameVersion.X, "ARCHIE", LanguageID.English);
        var when = new DateTime(2026, 9, 3, 18, 42, 0);
        xy.Played.LastSavedDate = when;

        Assert.Equal(when, SaveEngine.LastSavedInGame(xy));
    }

    [Fact]
    public void AnUnsetClockGivesNoTime()
    {
        var xy = (SAV6XY)BlankSaveFile.Get(GameVersion.X, "ARCHIE", LanguageID.English);
        xy.Played.LastSavedDate = null;

        Assert.Null(SaveEngine.LastSavedInGame(xy));
    }

    [Theory]
    [InlineData(GameVersion.E)]
    [InlineData(GameVersion.HG)]
    [InlineData(GameVersion.C)]
    public void GamesThatKeepNoSaveTimeGiveNone(GameVersion version)
    {
        Assert.Null(SaveEngine.LastSavedInGame(BlankSaveFile.Get(version, "ARCHIE", LanguageID.English)));
    }
}
