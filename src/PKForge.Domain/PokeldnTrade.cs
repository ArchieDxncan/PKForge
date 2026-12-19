namespace PKForge.Domain;

/// <summary>Who starts the Sword/Shield session: pokeldn, which the Switch joins from its Link Trade
/// search, or the Switch's own search, which pokeldn joins.</summary>
public enum PokeldnRole { Host, Join }

/// <summary>How pokeldn reaches the Switch: the game's hidden LAN mode over this PC's network (no keys, no
/// radio), or local wireless through a USB Wi-Fi adapter run by ldnd (needs the Switch's keys).</summary>
public enum PokeldnLink { Lan, Wireless }

/// <summary>What one pokeldn log line says about the trade.</summary>
/// <remarks><see cref="Dropped"/>: the joiner cut the link because the trade's last steps stalled (pokeldn's
/// <c>--abort-on-stall</c>); the Switch may still have finished the trade.</remarks>
public enum PokeldnStage { Waiting, Connected, Shown, Trading, Traded, Failed, Dropped }

/// <summary>One log line read: the stage, a short sentence for the trade screen, and what else the line gives:
/// the trade number (<see cref="PokeldnStage.Trading"/>, <see cref="PokeldnStage.Traded"/>), the file of the
/// Pokémon the Switch put up (<see cref="PokeldnStage.Shown"/>), or the Switch trainer's name
/// (<see cref="PokeldnStage.Connected"/>, from the host).</summary>
public sealed record PokeldnStatus(PokeldnStage Stage, string Text, int? Trade = null, string? Path = null, string? Trainer = null);

/// <summary>
/// Sword/Shield trades through pokeldn (github.com/Decryptu/pokeldn), run as its own program:
/// <c>pokeldn.exe --run bin/swsh_host.py …</c>, as its own app starts every session. Over the game's LAN mode it
/// needs no radio and no Switch keys (pokeldn docs/swsh_session.md, LAN mode); over local wireless it needs the
/// keys and a radio, here a USB Wi-Fi adapter through ldnd (docs/hardware_adapters.md). The arguments follow
/// pokeldn's catalog entries <c>swsh-host</c>, <c>swsh-join</c>, <c>swsh-lan-host</c> and <c>swsh-lan</c>
/// (pokeldn/app/catalog.py, 0.71.1).
/// </summary>
public static class PokeldnTrade
{
    /// <summary>The name pokeldn's player shows on the console's trade screen.</summary>
    public const string PlayerName = "PKForge";

    /// <summary>The trainer name the Switch is shown for PKForge: <paramref name="trainer"/> (a save's own trainer, as the
    /// games keep it, up to 12 characters) when there is one, else <see cref="PlayerName"/>.</summary>
    public static string TrainerName(string? trainer) =>
        trainer?.Trim('\0', ' ') is { Length: > 0 } name ? (name.Length > 12 ? name[..12] : name) : PlayerName;

    /// <summary>How long a session stays up, in seconds: pokeldn's own default for both roles.</summary>
    public const int Seconds = 900;

    /// <summary>
    /// The console steps for <paramref name="role"/> over <paramref name="link"/>, as pokeldn's catalog gives them.
    /// Always four: what to set up, what to do on the Switch while a joining pokeldn waits (1) or while a hosting
    /// one waits (2), and what to do on the trade screen (3).
    /// </summary>
    public static IReadOnlyList<string> Steps(PokeldnRole role, PokeldnLink link = PokeldnLink.Lan) => link == PokeldnLink.Wireless
        ? role == PokeldnRole.Host
            ?
            [
                "Keep the Switch near this PC's Wi-Fi adapter, with its internet off for Y-Comm.",
                "Wait here until the trade session is up.",
                "Y-Comm → Link Trade (no Link Code) → press A on both messages, then wait.",
                $"{PlayerName} appears on the trade screen: choose a Pokémon and confirm.",
            ]
            :
            [
                "Keep the Switch near this PC's Wi-Fi adapter, with its internet off for Y-Comm.",
                "Y-Comm → Link Trade (no Link Code) → press A on both messages.",
                "Start here while the Switch is searching.",
                $"{PlayerName} appears on the trade screen: choose a Pokémon and confirm.",
            ]
        : role == PokeldnRole.Host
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
    /// <remarks>Every Pokémon the Switch puts up on its trade screen is written to <paramref name="shown"/> as it
    /// appears, before anyone confirms (pokeldn's <c>--save-shown</c>), so the trade screen can show it.</remarks>
    /// <remarks>Over local wireless <paramref name="keys"/> is the Switch's <c>prod.keys</c> file (pokeldn's
    /// <c>--keys</c>); the radio is chosen by the environment (<c>POKELDN_RADIO</c>), not the arguments.</remarks>
    public static IReadOnlyList<string> Arguments(PokeldnRole role, IReadOnlyList<string> offers, string received, string shown,
        PokeldnLink link = PokeldnLink.Lan, string? keys = null)
    {
        ArgumentOutOfRangeException.ThrowIfZero(offers.Count);
        var lan = link == PokeldnLink.Lan;
        if (!lan && string.IsNullOrWhiteSpace(keys)) throw new ArgumentException("Local wireless needs the Switch's keys file.", nameof(keys));
        var seconds = Seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var args = new List<string>();
        if (role == PokeldnRole.Host)
        {
            args.AddRange(["--run", "bin/swsh_host.py"]);
            if (lan) args.Add("--lan");
            args.AddRange(["--player-name", PlayerName, "--trainer-name", PlayerName, "--received", received, "--seconds", seconds]);
            if (!lan) args.AddRange(["--channel", WirelessChannel]);
        }
        else
        {
            args.AddRange(["--run", "bin/swsh_connect.py"]);
            if (lan) args.AddRange(["--lan", "auto"]);
            args.AddRange(["--preset", "trade", "--send-snapshot", "live"]);
            if (lan) args.AddRange(["--scans", "60"]);
            args.AddRange(["--snapshot-name", PlayerName, "--save-offered", received, "--hold", seconds]);
        }
        if (!lan) args.AddRange(["--keys", keys!]);
        args.Add("--save-shown");
        args.Add(shown);
        foreach (var offer in offers)
        {
            args.Add("--offer-file");
            args.Add(offer);
        }
        return args;
    }

    /// <summary>
    /// A trade PKForge plays itself (pokeldn docs/online.md, In a launcher): pokeldn hosts Sword/Shield with
    /// <c>--online</c>, so what it offers the console is what PKForge sends through the relay on this PC
    /// (<see cref="PokeldnOnline.OnlinePartner"/>), and it confirms only once both sides have. <paramref name="room"/>
    /// is the code of the online room only PKForge and this run share (<c>--online-code</c>); <paramref name="linkCode"/> the Link Code the Switch
    /// searches with (empty: none). pokeldn's own received files go to <paramref name="received"/>.
    /// </summary>
    public static IReadOnlyList<string> OnlineHost(PokeldnLink link, string linkCode, string room, string received, string? keys = null,
        string? trainer = null)
    {
        var lan = link == PokeldnLink.Lan;
        if (!lan && string.IsNullOrWhiteSpace(keys)) throw new ArgumentException("Local wireless needs the Switch's keys file.", nameof(keys));
        if (LinkCode(linkCode) is not { } code) throw new ArgumentException("A Link Code is 8 digits.", nameof(linkCode));
        var args = new List<string> { "--run", "bin/swsh_host.py" };
        if (lan) args.Add("--lan");
        args.AddRange(["--player-name", PlayerName, "--trainer-name", TrainerName(trainer), "--received", received,
            "--seconds", OnlineSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture), "--online", "--online-code", room]);
        if (code.Length > 0) args.AddRange(["--code", code]);
        if (!lan) args.AddRange(["--channel", WirelessChannel, "--keys", keys!]);
        return args;
    }

    /// <summary>How long a trade PKForge plays stays open: an hour.</summary>
    public const int OnlineSeconds = 3600;

    /// <summary>
    /// The Wi-Fi channel a local wireless host advertises on: 6, as pokeldn's own Trade (Host) does. Without one the
    /// network stays on whatever channel the adapter was on, where the Switch's search may never look.
    /// </summary>
    public const string WirelessChannel = "6";

    /// <summary>A Link Code as pokeldn takes it: 8 digits, spaces and dashes dropped; empty for none; null when it
    /// isn't one.</summary>
    public static string? LinkCode(string? typed)
    {
        var code = new string((typed ?? "").Where(c => c is not (' ' or '-')).ToArray());
        return code.Length == 0 || (code.Length == 8 && code.All(char.IsAsciiDigit)) ? code : null;
    }

    /// <summary>Where trade <paramref name="n"/> (from 1) writes what it received: the path itself for the first,
    /// <c>name-2.pk8</c> and on after it (pokeldn/pokemon.py, <c>trade_path</c>).</summary>
    public static string ReceivedPath(string path, int n)
    {
        if (n <= 1) return path;
        var folder = Path.GetDirectoryName(path) ?? "";
        return Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(path)}-{n}{Path.GetExtension(path)}");
    }

    /// <summary>The "ot" of a console trainer line's JSON; null when it has none.</summary>
    private static string? TrainerOf(string json)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            return document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && document.RootElement.TryGetProperty("ot", out var ot) && ot.ValueKind == System.Text.Json.JsonValueKind.String
                && ot.GetString() is { Length: > 0 } name ? name.Trim('\0', ' ') : null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    private const string EventPrefix = "[event] ";

    /// <summary>The status an event line's JSON gives: the Switch joining or leaving, or a trade completing.</summary>
    private static PokeldnStatus? Event(string json)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != System.Text.Json.JsonValueKind.Object || !root.TryGetProperty("event", out var kind)) return null;
            return kind.GetString() switch
            {
                "joined" => new(PokeldnStage.Connected, "Your Switch joined. Pick a Pokémon on the trade screen."),
                "left" => new(PokeldnStage.Waiting, SwitchLeft),
                "done" when root.TryGetProperty("kind", out var what) && what.GetString() == "trade"
                    && root.TryGetProperty("count", out var count) && count.TryGetInt32(out var n)
                    => new(PokeldnStage.Traded, $"Trade {n} done.", n),
                _ => null,
            };
        }
        catch (Exception error) when (error is System.Text.Json.JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>What <see cref="Read"/> says when the Switch has left a host's session.</summary>
    public const string SwitchLeft = "Your Switch left. Waiting for it to join again…";

    /// <summary>What a pokeldn log line says, or null for the many lines that only matter to a log.</summary>
    public static PokeldnStatus? Read(string line)
    {
        var text = line.Trim();
        if (text.Length == 0) return null;

        // PKForge's pokeldn (github.com/ArchieDxncan/pokeldn) says the same things as one JSON line each with
        // POKELDN_EVENTS=1 (pokeldn/events.py); the log lines below stay for a pokeldn without them.
        if (text.StartsWith(EventPrefix, StringComparison.Ordinal)) return Event(text[EventPrefix.Length..]);

        // The host (bin/swsh_host.py).
        if (text.StartsWith("[sw] up at ", StringComparison.Ordinal))
            return new(PokeldnStage.Waiting, "Waiting for your Switch to join from Link Trade…");
        if (text.StartsWith("[sw] ", StringComparison.Ordinal) && text.Contains(" seated at LDN node ", StringComparison.Ordinal))
            return new(PokeldnStage.Connected, "Your Switch joined. Pick a Pokémon on the trade screen.", Trainer: Seated(text));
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

        if (text.StartsWith("[sw] advertising comm id", StringComparison.Ordinal))
            return new(PokeldnStage.Waiting, "Waiting for your Switch to join from Link Trade…");

        // The other games' hosts: the console joining and leaving (bin/bdsp_host.py, pla_host.py, sv_host.py, za_host.py).
        const string joined = "Your Switch joined. Pick a Pokémon on the trade screen.";
        const string left = SwitchLeft;
        // Sword/Shield and Legends Arceus say so as they close after a trade; Arceus also as it lets a console go.
        if (text.StartsWith("[sw] the console left after the trade", StringComparison.Ordinal)
            || text.StartsWith("[pla] the console left after the trade", StringComparison.Ordinal)
            || (text.StartsWith("[pla] -> ", StringComparison.Ordinal) && text.Contains("the console is leaving", StringComparison.Ordinal)))
            return new(PokeldnStage.Waiting, left);
        if (text.StartsWith("[bh] ", StringComparison.Ordinal) && text.Contains("*** CONSOLE ASSOCIATED ***", StringComparison.Ordinal))
            return new(PokeldnStage.Connected, joined);
        if (text.StartsWith("[bh] ", StringComparison.Ordinal) && text.Contains(" the console left its seat", StringComparison.Ordinal))
            return new(PokeldnStage.Waiting, left);
        if ((text.StartsWith("[pla] -> ", StringComparison.Ordinal) || text.StartsWith("[sv] -> ", StringComparison.Ordinal))
            && text.Contains(": session join response (type 2", StringComparison.Ordinal))
            return new(PokeldnStage.Connected, joined);
        if (text.StartsWith("[sv] ", StringComparison.Ordinal) && text.Contains(": left the lobby", StringComparison.Ordinal))
            return new(PokeldnStage.Waiting, left);
        if (text.StartsWith("[za-host] a console is seated at ", StringComparison.Ordinal))
            return new(PokeldnStage.Connected, joined);
        if (text.StartsWith("[za-host] the console at ", StringComparison.Ordinal) && text.Contains(" left;", StringComparison.Ordinal))
            return new(PokeldnStage.Waiting, left);

        // The console's own trainer, from its link data (pokeldn/console_trainer.py; Scarlet/Violet as it joins).
        if (text.StartsWith("[trainer] ", StringComparison.Ordinal) && TrainerOf(text["[trainer] ".Length..]) is { } player)
            return new(PokeldnStage.Connected, joined, Trainer: player);

        // Either (pokeldn/pokemon.py, save_shown): written before the line, so the file is whole.
        const string shown = "[pokemon] saved the Pokemon the console showed, ";
        if (text.StartsWith(shown, StringComparison.Ordinal) && text.Length > shown.Length)
            return new(PokeldnStage.Shown, "Your Switch put a Pokémon up. Confirm on the Switch to trade.", Path: text[shown.Length..]);

        // The joiner (bin/swsh_connect.py).
        if (text.StartsWith("[cx] lan: browsing", StringComparison.Ordinal))
            return new(PokeldnStage.Waiting, "Looking for your Switch's Link Trade search…");
        if (text.StartsWith("[cx] lan: session", StringComparison.Ordinal))
            return new(PokeldnStage.Connected, "Found your Switch. Pick a Pokémon on the trade screen.");
        if (text.StartsWith("[cx] no LAN session answered", StringComparison.Ordinal))
            return new(PokeldnStage.Failed, "No Switch in LAN mode answered. Is it searching on the same network?");
        if (text.StartsWith("[cx] saw comm_id=", StringComparison.Ordinal))
            return new(PokeldnStage.Waiting, "Looking for your Switch's Link Trade search…");
        if (text.StartsWith("[cx] target ssid=", StringComparison.Ordinal) || text.StartsWith("[cx] *** ASSOCIATED ***", StringComparison.Ordinal))
            return new(PokeldnStage.Connected, "Found your Switch. Pick a Pokémon on the trade screen.");
        if (text.StartsWith("[cx] no matching search on the air", StringComparison.Ordinal))
            return new(PokeldnStage.Failed, "No Switch nearby was searching. Is it on Y-Comm → Link Trade?");
        if (text.StartsWith("[cx] the session is FULL", StringComparison.Ordinal))
            return new(PokeldnStage.Failed, "Your Switch's trade session is full.");
        if (text.StartsWith("[rx]", StringComparison.Ordinal) && text.Contains("saved to ", StringComparison.Ordinal))
            return new(PokeldnStage.Traded, "Trade done.");
        if (text.StartsWith("[tx] *** THE LADDER STALLED", StringComparison.Ordinal))
            return new(PokeldnStage.Dropped, "The link dropped at the end of the trade. Check your Switch.");

        return null;
    }

    /// <summary>The name in "… seated at LDN node 1 ('Name')": Python's repr, single or double quoted.</summary>
    private static string? Seated(string text)
    {
        var open = text.IndexOf(" (", text.IndexOf(" seated at LDN node ", StringComparison.Ordinal), StringComparison.Ordinal);
        if (open < 0 || !text.EndsWith(')')) return null;
        var name = text[(open + 2)..^1];
        // Python's repr of bytes (b'Name\x00\x00'): its escapes are the name's UTF-8 bytes, NULs pad it.
        var bytes = name.Length >= 3 && name[0] == 'b' && (name[1] is '\'' or '"') && name[^1] == name[1];
        if (bytes) name = name[1..];
        if (name.Length >= 2 && (name[0] is '\'' or '"') && name[^1] == name[0]) name = name[1..^1];
        if (bytes) name = Unescape(name);
        name = name.TrimEnd('\0').Trim();
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    /// <summary>The text in a Python bytes literal's body: \xNN, \\, \' and \" escapes read as UTF-8 bytes.</summary>
    private static string Unescape(string body)
    {
        var bytes = new List<byte>();
        for (var i = 0; i < body.Length; i++)
        {
            if (body[i] == '\\' && i + 1 < body.Length)
            {
                var next = body[i + 1];
                if (next == 'x' && i + 3 < body.Length && byte.TryParse(body.AsSpan(i + 2, 2), System.Globalization.NumberStyles.HexNumber, null, out var b))
                {
                    bytes.Add(b);
                    i += 3;
                    continue;
                }
                if (next is '\\' or '\'' or '"')
                {
                    bytes.Add((byte)next);
                    i++;
                    continue;
                }
            }
            bytes.AddRange(System.Text.Encoding.UTF8.GetBytes(body[i].ToString()));
        }
        return System.Text.Encoding.UTF8.GetString([.. bytes]);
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
