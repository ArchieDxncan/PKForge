namespace PKForge.Domain;

/// <summary>
/// The trades of the Switch games other than Sword/Shield (<see cref="PokeldnTrade"/> has Sword/Shield's), all over local
/// wireless through the USB Wi-Fi adapter: pokeldn's entry point and arguments for each game and role (as pokeldn's own
/// Trade (Host) and Trade (Join) tools pass them, pokeldn/app/catalog.py), and the steps on the Switch.
/// Each run writes what the Switch sent into <c>received</c>, a folder of its own: a new file there is a finished trade,
/// whatever the game calls it in its log.
/// </summary>
public static class PokeldnGames
{
    /// <summary>The games traded here, by <c>TradeGames</c> key: FireRed/LeafGreen (the Switch's Game Boy Advance app),
    /// Let's Go, Brilliant Diamond/Shining Pearl, Legends Arceus, Scarlet/Violet and Legends Z-A.</summary>
    public static readonly IReadOnlyList<string> Keys = ["frlg", "lgpe", "bdsp", "pla", "sv", "za"];

    /// <summary>The trainer PKForge trades as, where a game needs one: name, ID and secret ID, gender (0) and PKHeX language (2, English).</summary>
    public const int TrainerId = 24680, SecretId = 13579;

    /// <summary>Let's Go's link-code Pokémon, in the picker's order: a digit of the Link Code picks one.</summary>
    public static readonly IReadOnlyList<string> LetsGoPickers =
        ["Pikachu", "Eevee", "Bulbasaur", "Charmander", "Squirtle", "Pidgey", "Caterpie", "Rattata", "Jigglypuff", "Diglett"];

    /// <summary>The games whose host needs a Link Code: with none set, they use 0000 0000.</summary>
    private static readonly HashSet<string> CodeAlways = ["pla", "za"];

    /// <summary>The Link Code a game's trade runs under: <paramref name="code"/> (8 digits, or empty for none), 0000 0000 where
    /// the game always has one. Let's Go uses only its first three digits (<see cref="LetsGoCode"/>).</summary>
    public static string CodeFor(string game, string code) =>
        code.Length == 0 && CodeAlways.Contains(game) ? "00000000" : code;

    /// <summary>Let's Go's three link-code Pokémon from the first three digits of <paramref name="code"/> (Pikachu ×3 for none).</summary>
    public static IReadOnlyList<string> LetsGoCode(string code) =>
        [.. Enumerable.Range(0, 3).Select(i => LetsGoPickers[i < code.Length && char.IsAsciiDigit(code[i]) ? code[i] - '0' : 0])];

    private static string Spaced(string code) => $"{code[..4]} {code[4..]}";

    /// <summary>
    /// pokeldn's arguments for one session: <paramref name="offers"/> are the record files offered, one per trade, in
    /// the game's own format; <paramref name="received"/> the run's own folder for what comes back; <paramref name="shown"/>
    /// the folder for what the Switch puts up; <paramref name="keys"/> the Switch's prod.keys; <paramref name="code"/> the Link
    /// Code (8 digits or empty); <paramref name="version"/> "firered" or "leafgreen" for FireRed/LeafGreen.
    /// </summary>
    public static IReadOnlyList<string> Arguments(string game, PokeldnRole role, IReadOnlyList<string> offers, string received,
        string shown, string keys, string code = "", string? version = null) =>
        Arguments(game, role, offers, received, shown, keys, code, version, onlineRoom: null);

    /// <summary>
    /// A live trade (Start a Live Trade): pokeldn hosts <paramref name="game"/> (Brilliant Diamond/Shining Pearl, Legends
    /// Arceus, Scarlet/Violet or Legends Z-A) with <c>--online</c>, so what it offers the Switch is what PKForge sends
    /// through the relay, in the online room <paramref name="room"/> only they share (pokeldn docs/online.md, In a launcher).
    /// With <paramref name="capture"/>, pokeldn writes every message to and from the Switch there, one JSON line each;
    /// <paramref name="trainer"/> is the name the Switch is shown for its partner (a save's trainer; else PKForge).
    /// </summary>
    public static IReadOnlyList<string> OnlineHost(string game, string received, string shown, string keys, string code, string room,
        string? capture = null, string? trainer = null)
    {
        if (game is not ("bdsp" or "pla" or "sv" or "za")) throw new ArgumentException($"PKForge doesn't play live trades with '{game}'.", nameof(game));
        ArgumentException.ThrowIfNullOrWhiteSpace(room);
        var args = Arguments(game, PokeldnRole.Host, [], received, shown, keys, code, null, room, trainer);
        if (capture is not null) args.AddRange(["--capture", capture]);
        return args;
    }

    private static List<string> Arguments(string game, PokeldnRole role, IReadOnlyList<string> offers, string received,
        string shown, string keys, string code, string? version, string? onlineRoom, string? trainer = null)
    {
        if (onlineRoom is null) ArgumentOutOfRangeException.ThrowIfZero(offers.Count);
        ArgumentException.ThrowIfNullOrWhiteSpace(keys);
        code = CodeFor(game, code);
        var name = PokeldnTrade.TrainerName(trainer);
        var ids = $"{TrainerId}:{SecretId}";
        string Out(string ext) => Path.Combine(received, $"{game}.{ext}");
        var host = role == PokeldnRole.Host;
        var args = new List<string> { "--run" };
        switch (game)
        {
            case "frlg":
                args.AddRange([host ? "bin/frlg_trade_host.py" : "bin/frlg_trade_join.py",
                    "--live", "--phy", "auto", "--slot", "0", "--ot", name, "--id", ids, "--out", Out("pk3"), "--language", "english"]);
                if (host) args.AddRange(["--version", version ?? "firered", "--channel", "11"]);
                args.AddRange(["--trades", offers.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
                break;
            case "lgpe" when host:
                args.AddRange(["bin/lgpe_host.py", "--first", "echo", "--trainer-name", name, "--our-trainer", ids,
                    "--received", Out("pb7"), "--code", string.Join(",", LetsGoCode(code).Select(p => p.ToLowerInvariant())), "--seconds", "1200"]);
                for (var i = 0; i < offers.Count; i++) args.AddRange([i == 0 ? "--offer" : "--next-offer", offers[i]]);
                break;
            case "lgpe":
                args.AddRange(["bin/lgpe_join.py", "--channels", "1,6,11", "--dwell", "2.5", "--connect", "--connect-seconds", "1800",
                    "--ack-peer-clock", "--ack-re-announce", "--facts", "lgpe_net_facts.json",
                    "--trainer-name", name, "--our-trainer", ids, "--received", Out("pb7")]);
                Offer("--offer");
                break;
            case "bdsp" when host:
                args.AddRange(["bin/bdsp_host.py", "--ldn-protocol", "1", "--complete-trade", "--save-theirs", Path.Combine(received, "bdsp"),
                    "--language", "2", "--name", name, "--trainer", $"{name}:{ids}", "--seconds", "1500"]);
                if (code.Length > 0) args.AddRange(["--password", code]);
                Offer("--offer");
                break;
            case "bdsp":
                args.AddRange(["bin/bdsp_connect.py", "--channels", "1,6,11", "--count", "9", "--connect", "5", "--join", "6",
                    "--reliable-ack", "--reliable-sweep", "3", "--room-walk", "15", "--room-pattern", "fixed",
                    "--room-walk-steps", "0", "--join-avatar", "0", "--answer-requests", "--state", "0",
                    "--recruiting", "0", "--answer-talk", "--can-talk", "0", "--initiate-talk",
                    "--initiate-delay", "3", "--after-approach", "0x06:0001000000", "--trade-reply",
                    "--complete-trade", "--src-var", $"0x{Random.Shared.Next():x8}",
                    "--trade-save-poke", Out("pb8"), "--language", "2",
                    "--name", name, "--trade-name", name, "--trade-tid", TrainerId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "--trade-sid", SecretId.ToString(System.Globalization.CultureInfo.InvariantCulture), "--hold", "600"]);
                Offer("--trade-template");
                break;
            case "pla" when host:
                args.AddRange(["bin/pla_host.py", "--channel", "6", "--session-update", "--sustain", "--clock", "--data-exchange",
                    "--game-channel", "--trade-box", "--player-name", name, "--gender", "0", "--offer-out", Out("pa8"),
                    "--code", code, "--seconds", "900"]);
                Offer("--trade-box-record");
                break;
            case "pla":
                args.AddRange(["bin/pla_join.py", "--player-name", name, "--gender", "0", "--offer-out", Out("pa8"), "--code", code]);
                Offer("--offer");
                break;
            case "sv" when host:
                args.AddRange(["bin/sv_host.py", "--channel", "6", "--seconds", "900", "--host-player-id", "00000000000000010000000000000000",
                    "--player-name", "POKELDN", "--rtt-probe", "--net-property", "--clock", "--net-stations", "4",
                    "--scarlet-response", "--join-seq", "0", "--update-first-seq", "0", "--update-seq", "1",
                    "--session-flags", "0x00", "--no-session-ack", "--update-delay", "2.03",
                    "--host-player-name", " ", "--record-delay", "0.17",
                    "--send-at", "0.06:0x7c:1:b90104b902b9027b0001b902b902320201b902b902320101b902b902320301",
                    "--send-at", "0.06:0x81:1:0000000000f38800000000",
                    "--send-at", "0.04:0x81:5:000500000ff00800000000",
                    "--announce", "--announce-delay", "5.25",
                    "--send-at", "6.00:0x7c:1:b90101b902b90280800001", "--offer-after-open", "2",
                    "--trainer-name", name, "--offer-out", Out("pk9")]);
                args.AddRange(code.Length > 0
                    ? ["--code", code]
                    : ["--game-data", "000000000000000000000000000000000000000000000000000000000000000000648cf400000000"]);
                Offer("--trade-offer");
                break;
            case "sv":
                args.AddRange(["bin/sv_join.py", "--phy", "auto", "--seconds", "1500", "--hold", "900", "--channels", "1,6,11",
                    "--dwell", "0.4", "--connect-timeout", "6", "--open-delay", "0.3", "--record-delay", "0.3",
                    "--session-join", "--answer-migration", "--net-ack", "--ack-flags", "0x00",
                    "--game-channel", "--announce-timeout", "20", "--rtt-delay", "0.3",
                    "--trainer-name", name, "--offer-out", Out("pk9")]);
                if (code.Length > 0) args.AddRange(["--code", code]);
                Offer("--trade-offer");
                break;
            case "za" when host:
                args.AddRange(["bin/za_host.py", "--trainer-name", name, "--offer-out", Out("pa9"), "--code", code, "--seconds", "900"]);
                Offer("--trade-offer");
                break;
            case "za":
                args.AddRange(["bin/za_join.py", "--channels", "1,6,11", "--dwell", "0.35", "--seconds", "1200", "--hold", "900",
                    "--quiet-seat", "25", "--connect-timeout", "6", "--mac", "02:11:32:54:76:98", "--game",
                    "--offer-delay", "4", "--trainer-name", name, "--offer-out", Out("pa9"), "--code", code]);
                Offer("--trade-offer");
                break;
            default:
                throw new ArgumentException($"PKForge doesn't trade with '{game}' this way.", nameof(game));
        }
        if (onlineRoom is not null) args.AddRange(["--online", "--online-code", onlineRoom]);
        args.AddRange(["--save-shown", shown, "--keys", keys]);
        // FireRed/LeafGreen takes its party as plain files at the end.
        if (game == "frlg") args.AddRange(offers);
        return args;

        void Offer(string flag)
        {
            foreach (var offer in offers) args.AddRange([flag, offer]);
        }
    }

    /// <summary>
    /// What to do on the Switch, in the trade screen's four steps: [0] before starting, [1] while PKForge looks for the
    /// Switch (joining), [2] while PKForge waits for it (hosting), [3] once it is linked.
    /// </summary>
    public static IReadOnlyList<string> Steps(string game, PokeldnRole role, string code = "")
    {
        code = CodeFor(game, code);
        const string near = "Keep the Switch near this PC's Wi-Fi adapter.";
        var name = PokeldnTrade.PlayerName;
        var host = role == PokeldnRole.Host;
        var withCode = code.Length > 0 ? $"Link Code {Spaced(code)}" : "no Link Code";
        var (search, linked) = game switch
        {
            "frlg" => host
                ? ("Pokémon Center 2F, the third attendant: Direct Corner → Trade Center → Join Group, then pick " + name + ".",
                   "Choose the Pokémon to trade and confirm. After the last trade, Cancel and Yes.")
                : ("Pokémon Center 2F, the third attendant: Direct Corner → Trade Center → Become Leader.",
                   $"Accept {name} when it appears, then choose and confirm."),
            "lgpe" => host
                ? ($"X → Communicate → Local Communication → Trade, enter {string.Join(", ", LetsGoCode(code))}, then search.",
                   "Choose a Pokémon and confirm.")
                : ("X → Communicate → Local Communication → Trade, enter any link code, then search.",
                   $"Offer and confirm once {name} shows."),
            "bdsp" => host
                ? ("Pokémon Center 2F, the left attendant: the Union Room" + (code.Length > 0 ? $", password {Spaced(code)}." : ", plain Yes (no password).")
                   + $" {name} appears in the room.",
                   "Y → Communicate → Trade Pokémon; accept the greeting, then choose and confirm.")
                : ("Pokémon Center 2F, the left attendant: the Union Room, plain Yes. Wait in the room, clear of the walls.",
                   "Y → Communicate → Trade Pokémon, then wait: the greeting comes up by itself."),
            "pla" => ($"Talk to the trade NPC in Jubilife Village: trade, local, past the warning, enter {withCode} and press + to search.",
                   "Offer a Pokémon and confirm. Leave the trade running until it ends."),
            "sv" => ($"X → Poké Portal → Link Trade, offline, {withCode}, then search.", "Offer and confirm on the trade screen."),
            "za" => ($"X → Link Play → Link Trade → Nearby Players, {withCode}, then search.",
                   "Pick on the trade box, offer, then trade. Back out with B after the last trade."),
            _ => throw new ArgumentException($"PKForge doesn't trade with '{game}' this way.", nameof(game)),
        };
        return host
            ? [near, "Wait here until the trade session is up.", search, linked]
            : [near, search, "Start here while the Switch is searching.", linked];
    }

    /// <summary>The record formats a game's trade writes, as file extensions without the dot.</summary>
    public static readonly IReadOnlyList<string> ReceivedExtensions = ["pk3", "pb7", "pk8", "pb8", "pa8", "pk9", "pa9"];
}
