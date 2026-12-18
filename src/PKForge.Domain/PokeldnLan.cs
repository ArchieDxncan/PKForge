namespace PKForge.Domain;

/// <summary>Who starts the Sword/Shield LAN session: pokeldn, which the Switch joins from its Link Trade
/// search, or the Switch's own search, which pokeldn joins.</summary>
public enum PokeldnRole { Host, Join }

/// <summary>What one pokeldn log line says about the trade.</summary>
public enum PokeldnStage { Waiting, Connected, Trading, Traded, Failed }

/// <summary>One log line read: the stage, a short sentence for the waiting screen, and for
/// <see cref="PokeldnStage.Trading"/> and <see cref="PokeldnStage.Traded"/> the trade number when the line gives it.</summary>
public sealed record PokeldnStatus(PokeldnStage Stage, string Text, int? Trade = null);

/// <summary>
/// Sword/Shield trades over the game's LAN mode through pokeldn (github.com/Decryptu/pokeldn), run as its own
/// program: <c>pokeldn.exe --run bin/swsh_host.py …</c>, as its own app starts every session. LAN mode needs no
/// radio board and no Switch keys (pokeldn docs/swsh_session.md, LAN mode). The arguments follow pokeldn's
/// catalog entries <c>swsh-lan-host</c> and <c>swsh-lan</c> (pokeldn/app/catalog.py, 0.71.1).
/// </summary>
public static class PokeldnLan
{
    /// <summary>The name pokeldn's player shows on the console's trade screen.</summary>
    public const string PlayerName = "PKForge";

    /// <summary>How long a session stays up, in seconds: pokeldn's own default for both roles.</summary>
    public const int Seconds = 900;

    /// <summary>The console steps for <paramref name="role"/>, as pokeldn's catalog gives them.</summary>
    public static IReadOnlyList<string> Steps(PokeldnRole role) => role == PokeldnRole.Host
        ?
        [
            "In Options, press L, R and the Left Stick together to turn on LAN mode.",
            "Keep the Switch and this PC on the same network.",
            "Y-Comm → Link Trade (any Link Code or none) → press A on both messages.",
            $"{PlayerName} appears on the trade screen: choose a Pokémon and confirm.",
        ]
        :
        [
            "In Options, press L, R and the Left Stick together to turn on LAN mode.",
            "Y-Comm → Link Trade (any Link Code or none) → press A on both messages.",
            "Start here while the Switch is searching, on the same network as this PC.",
            $"{PlayerName} appears on the trade screen: choose a Pokémon and confirm.",
        ];

    /// <summary>
    /// The arguments after <c>pokeldn.exe</c>: one queued <c>.pk8</c> per trade, in order, and where the first
    /// received Pokémon is written (the later ones by <see cref="ReceivedPath"/>).
    /// </summary>
    public static IReadOnlyList<string> Arguments(PokeldnRole role, IReadOnlyList<string> offers, string received)
    {
        ArgumentOutOfRangeException.ThrowIfZero(offers.Count);
        var args = role == PokeldnRole.Host
            ? new List<string>
            {
                "--run", "bin/swsh_host.py", "--lan",
                "--player-name", PlayerName, "--trainer-name", PlayerName,
                "--received", received, "--seconds", Seconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            }
            : new List<string>
            {
                "--run", "bin/swsh_connect.py", "--lan", "auto", "--preset", "trade", "--send-snapshot", "live", "--scans", "60",
                "--snapshot-name", PlayerName,
                "--save-offered", received, "--hold", Seconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            };
        foreach (var offer in offers)
        {
            args.Add("--offer-file");
            args.Add(offer);
        }
        return args;
    }

    /// <summary>Where trade <paramref name="n"/> (from 1) writes what it received: the path itself for the first,
    /// <c>name-2.pk8</c> and on after it (pokeldn/pokemon.py, <c>trade_path</c>).</summary>
    public static string ReceivedPath(string path, int n)
    {
        if (n <= 1) return path;
        var folder = Path.GetDirectoryName(path) ?? "";
        return Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(path)}-{n}{Path.GetExtension(path)}");
    }

    /// <summary>What a pokeldn log line says, or null for the many lines that only matter to a log.</summary>
    public static PokeldnStatus? Read(string line)
    {
        var text = line.Trim();
        if (text.Length == 0) return null;

        // The host (bin/swsh_host.py).
        if (text.StartsWith("[sw] up at ", StringComparison.Ordinal))
            return new(PokeldnStage.Waiting, "Waiting for your Switch to join from Link Trade…");
        if (text.StartsWith("[sw] ", StringComparison.Ordinal) && text.Contains(" seated at LDN node ", StringComparison.Ordinal))
            return new(PokeldnStage.Connected, "Your Switch joined. Pick a Pokémon on the trade screen.");
        if (text.StartsWith("[sw] ", StringComparison.Ordinal) && text.EndsWith(" starts", StringComparison.Ordinal)
            && Number(text, ": trade ") is { } starting)
            return new(PokeldnStage.Trading, $"Trade {starting} under way…", starting);
        if (text.StartsWith("[sw] trade ", StringComparison.Ordinal) && text.Contains(" complete", StringComparison.Ordinal)
            && Number(text, "[sw] trade ") is { } done)
            return new(PokeldnStage.Traded, $"Trade {done} done.", done);
        if (text.StartsWith("[sw] the network did not come up", StringComparison.Ordinal))
            return new(PokeldnStage.Failed, "The LAN session could not start on this PC.");
        if (text.StartsWith("[sw] no console browsed", StringComparison.Ordinal))
            return new(PokeldnStage.Failed, "Your Switch never searched on this PC's network. Is LAN mode on?");

        // The joiner (bin/swsh_connect.py).
        if (text.StartsWith("[cx] lan: browsing", StringComparison.Ordinal))
            return new(PokeldnStage.Waiting, "Looking for your Switch's Link Trade search…");
        if (text.StartsWith("[cx] lan: session", StringComparison.Ordinal))
            return new(PokeldnStage.Connected, "Found your Switch. Pick a Pokémon on the trade screen.");
        if (text.StartsWith("[cx] no LAN session answered", StringComparison.Ordinal))
            return new(PokeldnStage.Failed, "No Switch in LAN mode answered. Is it searching on the same network?");
        if (text.StartsWith("[rx]", StringComparison.Ordinal) && text.Contains("saved to ", StringComparison.Ordinal))
            return new(PokeldnStage.Traded, "Trade done.");

        return null;
    }

    private static int? Number(string text, string after)
    {
        var at = text.IndexOf(after, StringComparison.Ordinal);
        if (at < 0) return null;
        var start = at + after.Length;
        var end = start;
        while (end < text.Length && char.IsAsciiDigit(text[end])) end++;
        return end > start && int.TryParse(text.AsSpan(start, end - start), out var n) ? n : null;
    }
}
