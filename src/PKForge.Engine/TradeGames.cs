using PKHeX.Core;

namespace PKForge.Engine;

/// <summary>A game pokeldn can trade with, in release order; <see cref="Format"/> is the record the offer is made as.</summary>
public sealed record TradeGame(string Key, string Name, int Released, string Format);

/// <summary>
/// Which games a Pokémon can be traded into, oldest first. A game released before the Pokémon's own game is left
/// out, except that Sword/Shield, Brilliant Diamond/Shining Pearl, Legends Arceus and Scarlet/Violet take each
/// other's Pokémon (HOME converts between them). A Legends Z-A Pokémon goes only to Legends Z-A; FireRed/LeafGreen
/// takes only Gen 3 Pokémon, and Let's Go only its own and Pokémon GO's. Whether the species itself is in the
/// game is the transfer's own check, made when the offer is.
/// </summary>
public static class TradeGames
{
    public static readonly TradeGame FireRedLeafGreen = new("frlg", "FireRed/LeafGreen", 200401, "PK3");
    public static readonly TradeGame LetsGo = new("lgpe", "Let's Go Pikachu/Eevee", 201811, "PB7");
    public static readonly TradeGame SwordShield = new("swsh", "Sword/Shield", 201911, "PK8");
    public static readonly TradeGame BrilliantDiamond = new("bdsp", "Brilliant Diamond/Shining Pearl", 202111, "PB8");
    public static readonly TradeGame LegendsArceus = new("pla", "Legends Arceus", 202201, "PA8");
    public static readonly TradeGame ScarletViolet = new("sv", "Scarlet/Violet", 202211, "PK9");
    public static readonly TradeGame LegendsZA = new("za", "Legends Z-A", 202510, "PA9");

    /// <summary>Every game pokeldn trades with, oldest first.</summary>
    public static readonly IReadOnlyList<TradeGame> All =
        [FireRedLeafGreen, LetsGo, SwordShield, BrilliantDiamond, LegendsArceus, ScarletViolet, LegendsZA];

    /// <summary>
    /// Seconds from a trade's last step (when pokeldn says it is complete) to the Switch showing the Pokémon that came
    /// over, at the end of its own trade animation: pokeldn's measurements (docs/hardware_esp32.md, marked by hand, up
    /// to 2 s late; Scarlet and Violet's set by eye against a Violet trade). The trade scene opens its ball then.
    /// </summary>
    public static double ArrivalSeconds(TradeGame game) => game.Key switch
    {
        "frlg" => 22.7,
        "lgpe" => 15.3,
        "swsh" => 15.0,
        "bdsp" => 18.6,
        "pla" => 28.5,
        "sv" => 17.8,
        _ => 26.2,
    };

    /// <summary>The generation <paramref name="game"/>'s records belong to.</summary>
    public static int Generation(TradeGame game) => game.Format switch
    {
        "PK3" => 3,
        "PB7" => 7,
        "PK8" or "PB8" or "PA8" => 8,
        _ => 9,
    };

    /// <summary>The version a blank save of <paramref name="game"/> is made as, to check an offer in
    /// (<paramref name="leafGreen"/>: FireRed/LeafGreen's LeafGreen).</summary>
    public static GameVersion Version(TradeGame game, bool leafGreen = false) => game.Key switch
    {
        "frlg" => leafGreen ? GameVersion.LG : GameVersion.FR,
        "lgpe" => GameVersion.GP,
        "swsh" => GameVersion.SW,
        "bdsp" => GameVersion.BD,
        "pla" => GameVersion.PLA,
        "sv" => GameVersion.VL,
        _ => GameVersion.ZA,
    };

    /// <summary>Gen 3's games that trade with FireRed/LeafGreen: those two, Ruby, Sapphire, Emerald, Colosseum and XD.</summary>
    private static readonly HashSet<string> Gen3Names =
        [.. new[] { GameVersion.R, GameVersion.S, GameVersion.E, GameVersion.FR, GameVersion.LG, GameVersion.COLO, GameVersion.XD }
            .Select(GameInfo.GetVersionName)];

    /// <summary>
    /// The game an open save trades with, of those pokeldn trades with, from its records' context (the snapshot's
    /// Format) and the games it can be: Gen 3's own games (Ruby, Sapphire, Emerald, Colosseum, XD) trade with
    /// FireRed/LeafGreen; null for any other (ROM hacks included). <c>LeafGreen</c> is true for a LeafGreen save, false
    /// for FireRed, and null when the Switch's game is still to be asked.
    /// </summary>
    public static (TradeGame Game, bool? LeafGreen)? ForSave(string context, IReadOnlyList<string> gameNames) => context switch
    {
        "Gen3" when gameNames.Any(Gen3Names.Contains) =>
            (FireRedLeafGreen, gameNames.Contains(GameInfo.GetVersionName(GameVersion.LG)) ? true
                : gameNames.Contains(GameInfo.GetVersionName(GameVersion.FR)) ? false : null),
        "Gen7b" => (LetsGo, false),
        "Gen8" => (SwordShield, false),
        "Gen8b" => (BrilliantDiamond, false),
        "Gen8a" => (LegendsArceus, false),
        "Gen9" => (ScarletViolet, false),
        "Gen9a" => (LegendsZA, false),
        _ => null,
    };

    /// <summary>The games HOME converts between.</summary>
    private static readonly HashSet<string> HomeLinked = [SwordShield.Key, BrilliantDiamond.Key, LegendsArceus.Key, ScarletViolet.Key];

    /// <summary>The games <paramref name="data"/> can be traded into, oldest first; none when it can't be read.</summary>
    public static IReadOnlyList<TradeGame> For(byte[] data, string? format)
    {
        var pk = EntityBytes.Parse(data, format);
        return pk is null || pk.Species == 0 || pk.IsEgg ? [] : For(pk.Version);
    }

    /// <summary>The games a Pokémon from <paramref name="origin"/> can be traded into, oldest first.</summary>
    public static IReadOnlyList<TradeGame> For(GameVersion origin)
    {
        if (origin is GameVersion.ZA) return [LegendsZA];
        var home = HomeGameOf(origin);
        if (home is not null) return [.. All.Where(g => HomeLinked.Contains(g.Key) || g.Released >= home.Released)];
        var released = Released(origin);
        // Gen 3's games all trade with each other: Emerald, though newer, trades with FireRed/LeafGreen.
        return [.. All.Where(game => (game.Released >= released || game == FireRedLeafGreen) && Takes(game, origin))];
    }

    /// <summary>The HOME-linked game <paramref name="origin"/> belongs to, or null.</summary>
    private static TradeGame? HomeGameOf(GameVersion origin) => origin switch
    {
        GameVersion.SW or GameVersion.SH => SwordShield,
        GameVersion.BD or GameVersion.SP => BrilliantDiamond,
        GameVersion.PLA => LegendsArceus,
        GameVersion.SL or GameVersion.VL => ScarletViolet,
        _ => null,
    };

    /// <summary>The two older games take only some origins: FireRed/LeafGreen only Gen 3's, Let's Go only its own and GO's.</summary>
    private static bool Takes(TradeGame game, GameVersion origin)
    {
        if (game == FireRedLeafGreen) return origin is GameVersion.R or GameVersion.S or GameVersion.E or GameVersion.FR or GameVersion.LG or GameVersion.CXD;
        if (game == LetsGo) return origin is GameVersion.GP or GameVersion.GE or GameVersion.GO;
        return true;
    }

    /// <summary>When <paramref name="origin"/> came out (year and month, first release); 0 when unknown, which
    /// lists every game that takes it.</summary>
    public static int Released(GameVersion origin) => origin switch
    {
        GameVersion.RD or GameVersion.GN or GameVersion.BU or GameVersion.YW => 199602,
        GameVersion.GD or GameVersion.SI => 199911,
        GameVersion.C => 200012,
        GameVersion.R or GameVersion.S => 200211,
        GameVersion.CXD => 200311,
        GameVersion.FR or GameVersion.LG => 200401,
        GameVersion.E => 200409,
        GameVersion.D or GameVersion.P => 200609,
        GameVersion.Pt => 200809,
        GameVersion.HG or GameVersion.SS => 200909,
        GameVersion.B or GameVersion.W => 201009,
        GameVersion.B2 or GameVersion.W2 => 201206,
        GameVersion.X or GameVersion.Y => 201310,
        GameVersion.OR or GameVersion.AS => 201411,
        GameVersion.GO => 201607,
        GameVersion.SN or GameVersion.MN => 201611,
        GameVersion.US or GameVersion.UM => 201711,
        GameVersion.GP or GameVersion.GE => 201811,
        GameVersion.SW or GameVersion.SH => 201911,
        GameVersion.BD or GameVersion.SP => 202111,
        GameVersion.PLA => 202201,
        GameVersion.SL or GameVersion.VL => 202211,
        GameVersion.ZA => 202510,
        _ => 0,
    };
}
