using PKHeX.Core;

namespace PKForge.Engine.Home;

/// <summary>The origin game and met place HOME still keeps for a Pokémon shown with a stand-in.</summary>
public sealed record HomeOriginalMet(string VersionName, string MetLocationName, int MetLevel, string MetDate);

/// <summary>
/// The game a Pokémon really came from when it sits in Sword/Shield's format. HOME writes Sword or
/// Shield as the origin game of a Pokémon from Legends: Arceus, BD/SP, S/V, FR/LG (Virtual Console)
/// or Let's Go when it goes to Sword/Shield, and keeps the real one only as a stand-in met location
/// (60000 = Legends: Arceus, and so on). The real met place is not kept there at all.
/// </summary>
public static class HomeOrigin
{
    /// <summary>Its met location is one of HOME's stand-ins for another game.</summary>
    public static bool IsStandIn(PKM pk) =>
        pk.Context == EntityContext.Gen8 && LocationsHOME.IsLocationSWSH(pk.MetLocation);

    /// <summary>A met location number that is one of HOME's stand-ins (meaningful in Sword/Shield's format).</summary>
    public static bool IsStandInLocation(int location) =>
        location is >= 0 and <= ushort.MaxValue && LocationsHOME.IsLocationSWSH((ushort)location);

    /// <summary>The game to show as its origin: the real one behind a stand-in, else its own.</summary>
    public static GameVersion ShownVersion(PKM pk) =>
        IsStandIn(pk) ? LocationsHOME.GetVersionSWSHOriginal(pk.MetLocation) : pk.Version;
}
