namespace PKForge.Domain;

/// <summary>
/// The Home shelf's filter keys ("all", the orders "release", "newest", "az", "recent",
/// "playtime", "trainer", "gen1".."gen9", a console bucket, "vanilla", "hacks"), their chip
/// captions and what each lets through. Keys are persisted, so existing ones are never renamed.
/// </summary>
public static class ShelfFilter
{
    public const string Default = "all";

    private static readonly string[] Keys =
    [
        "all", "release", "az", "vanilla", "hacks", "recent", "newest", "playtime", "trainer",
        "gb", "gbmono", "gbc", "gba", "ds", "3ds", "switch",
        "gen1", "gen2", "gen3", "gen4", "gen5", "gen6", "gen7", "gen8", "gen9",
    ];

    /// <summary>A persisted key, or <see cref="Default"/> when it is unknown (older or newer app).</summary>
    public static string Normalize(string? key) => key is not null && Keys.Contains(key) ? key : Default;

    /// <summary>The chip text after "Filter · ".</summary>
    public static string CaptionOf(string? key) => Normalize(key) switch
    {
        "release" => "Release",
        "az" => "A-Z",
        "recent" => "Recently played",
        "newest" => "Newest first",
        "playtime" => "Most played",
        "trainer" => "Trainer",
        "vanilla" => "Vanilla",
        "hacks" => "ROM hacks",
        "gb" => "Game Boy",
        "gbmono" => "GB",
        "gbc" => "GBC",
        "gba" => "GBA",
        "ds" => "DS",
        "3ds" => "3DS",
        "switch" => "Switch",
        var k when k.StartsWith("gen", StringComparison.Ordinal) => $"Gen {Roman(k[3] - '0')}",
        _ => "All",
    };

    /// <summary>True when a cartridge of this game stays on the shelf under the filter.</summary>
    public static bool Matches(string? key, int generation, string gameLabel, bool isRomHack) => Normalize(key) switch
    {
        "vanilla" => !isRomHack,
        "hacks" => isRomHack,
        "gb" => ConsoleOf(generation, gameLabel) is "Game Boy" or "Game Boy Color",
        "gbmono" => ConsoleOf(generation, gameLabel) == "Game Boy",
        "gbc" => ConsoleOf(generation, gameLabel) == "Game Boy Color",
        "gba" => ConsoleOf(generation, gameLabel) == "GBA",
        "ds" => ConsoleOf(generation, gameLabel) == "DS",
        "3ds" => ConsoleOf(generation, gameLabel) == "3DS",
        "switch" => ConsoleOf(generation, gameLabel) == "Switch",
        var k when k.StartsWith("gen", StringComparison.Ordinal) => generation == k[3] - '0',
        _ => true,
    };

    /// <summary>
    /// The console a game shipped on. Gen I is the Game Boy (Yellow included), Gen II the
    /// Game Boy Color (Gold/Silver also boot on a Game Boy, Crystal does not; both are GBC
    /// games). Let's Go is a Switch game despite being generation 7 with the 3DS pair.
    /// </summary>
    public static string ConsoleOf(int generation, string gameLabel) =>
        gameLabel.StartsWith("Pokémon Let's Go", StringComparison.Ordinal)
            ? "Switch"
            : generation switch
            {
                1 => "Game Boy",
                2 => "Game Boy Color",
                3 => "GBA",
                4 or 5 => "DS",
                6 or 7 => "3DS",
                _ => "Switch",
            };

    /// <summary>
    /// The year a game came out, for the shelf's release order: Red/Blue (1996) through Legends: Z-A,
    /// with the GameCube side games and romhacks slotted next to the era they belong to. Unknown
    /// labels fall back to generation order, after every known game.
    /// </summary>
    public static int ReleaseYear(string label, int generation)
    {
        return label switch
        {
            // Substring traps first: FireRed contains "Red", HeartGold contains "Gold",
            // Omega Ruby contains "Ruby", Brilliant Diamond contains "Diamond"...
            _ when label.Contains("FireRed", StringComparison.Ordinal) || label.Contains("LeafGreen", StringComparison.Ordinal) ||
                    label.Contains("Unbound", StringComparison.Ordinal) || label.Contains("Radical Red", StringComparison.Ordinal) ||
                    label.Contains("GS Chronicles", StringComparison.Ordinal) || label.Contains("Fire Red Extended", StringComparison.Ordinal) ||
                    label.Contains("Crystal Advance", StringComparison.Ordinal) => 2004,
            // Emerald-engine hacks without a retail name in their label sit with Emerald.
            _ when label.Contains("Quetzal", StringComparison.Ordinal) || label.Contains("Heart and Soul", StringComparison.Ordinal) ||
                    label.Contains("pokeemerald-expansion", StringComparison.Ordinal) || label.Contains("Team Rocket Edition", StringComparison.Ordinal) ||
                    label.Contains("R.O.W.E.", StringComparison.Ordinal) || label.Contains("Elite Redux", StringComparison.Ordinal) ||
                    label.Contains("Lazarus", StringComparison.Ordinal) || label.Contains("Lucid", StringComparison.Ordinal) => 2004,
            _ when label.Contains("HeartGold", StringComparison.Ordinal) || label.Contains("SoulSilver", StringComparison.Ordinal) => 2009,
            _ when label.Contains("Black 2", StringComparison.Ordinal) || label.Contains("White 2", StringComparison.Ordinal) => 2012,
            _ when label.Contains("Omega", StringComparison.Ordinal) || label.Contains("Alpha", StringComparison.Ordinal) => 2014,
            _ when label.Contains("Ultra", StringComparison.Ordinal) => 2017,
            _ when label.Contains("Let's Go", StringComparison.Ordinal) => 2018,
            _ when label.Contains("Brilliant", StringComparison.Ordinal) || label.Contains("Shining", StringComparison.Ordinal) ||
                    label.Contains("Luminescent", StringComparison.Ordinal) => 2021,
            _ when label.Contains("Sword", StringComparison.Ordinal) || label.Contains("Shield", StringComparison.Ordinal) => 2019,
            _ when label.Contains("Legends: Arceus", StringComparison.Ordinal) => 2022,
            _ when label.Contains("Legends: Z-A", StringComparison.Ordinal) => 2025,
            _ when label.Contains("Colosseum", StringComparison.Ordinal) => 2003,
            _ when label.Contains("XD", StringComparison.Ordinal) => 2005,
            _ when label.Contains("Box", StringComparison.Ordinal) => 2002,
            _ when label.Contains("Red", StringComparison.Ordinal) || label.Contains("Blue", StringComparison.Ordinal) ||
                    label.Contains("Green", StringComparison.Ordinal) => 1996,
            _ when label.Contains("Yellow", StringComparison.Ordinal) => 1998,
            _ when label.Contains("Gold", StringComparison.Ordinal) || label.Contains("Silver", StringComparison.Ordinal) => 1999,
            _ when label.Contains("Crystal", StringComparison.Ordinal) => 2000,
            _ when label.Contains("Ruby", StringComparison.Ordinal) || label.Contains("Sapphire", StringComparison.Ordinal) => 2002,
            _ when label.Contains("Emerald", StringComparison.Ordinal) => 2004,
            _ when label.Contains("Diamond", StringComparison.Ordinal) || label.Contains("Pearl", StringComparison.Ordinal) => 2006,
            _ when label.Contains("Platinum", StringComparison.Ordinal) => 2008,
            _ when label.Contains("Black", StringComparison.Ordinal) || label.Contains("White", StringComparison.Ordinal) => 2010,
            _ when label.Contains("X", StringComparison.Ordinal) || label.Contains("Y", StringComparison.Ordinal) => 2013,
            _ when label.Contains("Sun", StringComparison.Ordinal) || label.Contains("Moon", StringComparison.Ordinal) => 2016,
            _ when label.Contains("Scarlet", StringComparison.Ordinal) || label.Contains("Violet", StringComparison.Ordinal) ||
                    label.Contains("Compass", StringComparison.Ordinal) => 2022,
            _ => generation * 1000,
        };
    }

    /// <summary>
    /// The Pokémon format a Switch game stores ("PB7" for Let's Go, "PK8" for Sword/Shield...), read
    /// from its label as the shelf writes it ("Pokémon Let's Go, Eevee!"), so a Pokémon from HOME can
    /// arrive with HOME's own data for that game. Null for anything else, or a label it cannot tell.
    /// </summary>
    public static string? SwitchFormatOf(int generation, string gameLabel)
    {
        if (ConsoleOf(generation, gameLabel) != "Switch") return null;
        bool Named(params string[] names) => names.Any(name => gameLabel.Contains(name, StringComparison.OrdinalIgnoreCase));
        return generation switch
        {
            7 => "PB7",
            8 when Named("Brilliant Diamond", "Shining Pearl", "BDSP") => "PB8",
            8 when Named("Legends: Arceus", "Legends Arceus") => "PA8",
            8 when Named("Sword", "Shield") => "PK8",
            9 when Named("Legends: Z-A", "Legends Z-A") => "PA9",
            9 when Named("Scarlet", "Violet") => "PK9",
            _ => null,
        };
    }

    /// <summary>
    /// A ROM hack: the player marked it as one (any "hack-" choice, or a hack title such as
    /// Unbound), or the bytes are a hack-only layout (CFRU, Recharged Yellow,
    /// Quetzal, Soul Gold, pokeemerald-expansion, Origin HeartGold).
    /// </summary>
    public static bool IsRomHack(ResolvedSaveIdentity? identity, SaveIdentityGuess? guess)
    {
        if (identity?.GameChoiceId is { } id)
            return id.StartsWith("hack-", StringComparison.Ordinal) || IsHackFormat(SaveIdentityRules.FormatOfChoice(id));
        return IsHackFormat(identity?.Format ?? guess?.Format ?? SaveFormat.Auto);
    }

    private static bool IsHackFormat(SaveFormat format) =>
        format is SaveFormat.Unbound or SaveFormat.RadicalRed or SaveFormat.GsChronicles
            or SaveFormat.RechargedYellow or SaveFormat.Quetzal or SaveFormat.SoulGold or SaveFormat.Expansion
            or SaveFormat.OriginHeartGold or SaveFormat.EliteRedux
            or SaveFormat.FireRedExtended or SaveFormat.CrystalAdvanceRedux;

    /// <summary>A play time as the saves write it ("123:45", "123:45:06") in seconds; -1 when there is none.</summary>
    public static long PlaySeconds(string? playTime)
    {
        if (string.IsNullOrWhiteSpace(playTime)) return -1;
        var parts = playTime.Trim().Split(':');
        if (parts.Length is < 2 or > 3) return -1;
        long total = 0;
        foreach (var part in parts)
        {
            if (!long.TryParse(part, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value)) return -1;
            total = total * 60 + value;
        }
        return parts.Length == 2 ? total * 60 : total;
    }

    private static string Roman(int n) => n switch
    {
        1 => "I", 2 => "II", 3 => "III", 4 => "IV", 5 => "V", 6 => "VI", 7 => "VII", 8 => "VIII", 9 => "IX", _ => n.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };
}
