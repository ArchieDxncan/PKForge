using PKForge.Domain;
using PKHeX.Core;

namespace PKForge.Engine.Home;

/// <summary>A game file of a Pokémon, as the app's transfers take one: bytes, format, name.</summary>
public sealed record HomeGameCopy(byte[] Data, string Format, string Nickname);

/// <summary>
/// The HOME tracker's engine side for the app, in bytes and formats (the app never handles
/// PKHeX entities): reading HOME records, the game file HOME would make of one, recognising a
/// game's Pokémon, what it did since, and the updated copy for HOME.
/// </summary>
public static class HomeTracking
{
    /// <summary>The game file a copy out of HOME starts from (HOME's own data for a Switch game it has,
    /// else Sword/Shield's), for the transfer into any game to convert from.</summary>
    public static HomeGameCopy? GameCopy(HomeEntity home) =>
        home.ToGameFormat() is { } pk ? Copy(pk) : null;

    /// <summary>
    /// The game file HOME makes for the game whose format is <paramref name="targetFormat"/> ("PB7" for
    /// Let's Go...): HOME's own data for that game when the Pokémon has been there (its Let's Go
    /// awakening values, size and moves), else made as HOME makes it. A format HOME has no game data
    /// for (an older game, or none given) gets <see cref="GameCopy(HomeEntity)"/>.
    /// </summary>
    public static HomeGameCopy? GameCopy(HomeEntity home, string? targetFormat)
    {
        if (SwitchType(targetFormat) is not { } type) return GameCopy(home);
        if (home.ToGameFormat(type) is not { } pk) return null;
        if (pk is PB7 letsGo) LetsGoMoves.Refill(letsGo, OtherGames(home));
        return Copy(pk);
    }

    /// <summary>
    /// What "Discard changes" puts in the game copy's slot: HOME's Pokémon in the game copy's
    /// format. A Switch game gets HOME's copy whole; an older game gets HOME's Pokémon transferred
    /// backwards (<see cref="CrossFormatConverter"/>) with the game copy's met data kept (and, on a
    /// Game Boy game, its DVs, which are what the game knows it by). Null with a reason.
    /// </summary>
    public static HomeGameCopy? RestoredCopy(HomeEntity home, byte[] gameBytes, string? gameFormat, out string? refusal)
    {
        refusal = null;
        if (SwitchType(gameFormat) is not null)
        {
            if (GameCopy(home, gameFormat) is { } copy && copy.Format == gameFormat) return copy;
            refusal = "HOME couldn't make its copy for this game.";
            return null;
        }
        if (EntityBytes.Parse(gameBytes, gameFormat) is not { Species: > 0 } game)
        {
            refusal = "The game copy could not be read.";
            return null;
        }
        if (home.ToGameFormat() is not { } held)
        {
            refusal = "HOME's copy could not be read.";
            return null;
        }
        var target = BlankSaveFile.Get(game.Context);
        if (CrossFormatConverter.Convert(held, target, out refusal)?.Entity is not { } back) return null;
        if (back.GetType() != game.GetType())
        {
            refusal = "HOME's Pokémon couldn't be put into this game's format.";
            return null;
        }
        KeepMetData(back, game);
        back.RefreshChecksum();
        var made = Copy(back);
        // The bytes keep the game copy's own size (a box record stays one).
        return gameBytes.Length == back.SIZE_STORED ? made with { Data = made.Data[..back.SIZE_STORED] } : made;
    }

    /// <summary>Where, when and how the game copy was met, onto <paramref name="into"/>.</summary>
    private static void KeepMetData(PKM into, PKM from)
    {
        if (from is GBPKM gb && into is GBPKM gbInto)
        {
            gbInto.DV16 = gb.DV16;
            if (from is ICaughtData2 caught && into is ICaughtData2 caughtInto) caughtInto.CaughtData = caught.CaughtData;
            return;
        }
        into.Version = from.Version;
        into.MetLocation = from.MetLocation;
        into.MetLevel = from.MetLevel;
        into.Ball = from.Ball;
        into.FatefulEncounter = from.FatefulEncounter;
        into.OriginalTrainerGender = from.OriginalTrainerGender;
        if (from.Format >= 4)
        {
            into.EggLocation = from.EggLocation;
            into.MetDate = from.MetDate;
            into.EggMetDate = from.EggMetDate;
        }
        if (from is IGroundTile tile && into is IGroundTile tileInto) tileInto.GroundTile = tile.GroundTile;
    }

    /// <summary>HOME's copies of a Pokémon for its other Switch games, HOME's own choice first: where a
    /// Let's Go copy without moves takes its moves from (<see cref="LetsGoMoves.Refill"/>).</summary>
    internal static IEnumerable<PKM?> OtherGames(HomeEntity home)
    {
        yield return home.ToGameFormat();
        foreach (var type in new[] { typeof(PK8), typeof(PB8), typeof(PA8), typeof(PK9), typeof(PA9) })
            yield return home.ToGameFormat(type);
    }

    /// <summary>The HOME record in <paramref name="record"/> (a .ph file's bytes), or null when it is not one.</summary>
    public static HomeEntity? ReadRecord(byte[]? record) => record is null ? null : HomeEntity.Read(record);

    /// <summary>The PKHeX type of a Switch game format HOME keeps game data for ("PK8", "PB7"...), else null.</summary>
    internal static Type? SwitchType(string? format) => format switch
    {
        nameof(PB7) => typeof(PB7),
        nameof(PK8) => typeof(PK8),
        nameof(PB8) => typeof(PB8),
        nameof(PA8) => typeof(PA8),
        nameof(PK9) => typeof(PK9),
        nameof(PA9) => typeof(PA9),
        _ => null,
    };

    /// <summary>The identity history and the Poképark know a game's Pokémon by (its "soul").</summary>
    public static string? SoulOf(byte[] bytes, string? format) =>
        EntityBytes.Parse(bytes, format) is { Species: > 0 } pk ? PokemonHistoryService.Soul(pk) : null;

    /// <summary>
    /// The soul of a Pokémon HOME tracking follows: one from a game. Null for a Cobblemon catch, which
    /// no game can put into HOME, so it is never matched or listed as missing from HOME.
    /// </summary>
    public static string? TrackedSoulOf(byte[] bytes, string? format) =>
        EntityBytes.Parse(bytes, format) is { Species: > 0 } pk && !Cobblemon.CobblemonConverter.IsCobblemonCatch(pk)
            ? PokemonHistoryService.Soul(pk)
            : null;

    /// <summary>What HOME's copy has that the game copy lacks (changes made on the Switch).</summary>
    public static IReadOnlyList<HomeChange> HomeChanges(HomeEntity home, byte[] gameBytes, string? format, HomeBaseline? homeAtLink, HomeBaseline? baseline = null) =>
        EntityBytes.Parse(gameBytes, format) is { Species: > 0 } pk ? HomeDiff.CompareHome(home, pk, homeAtLink, baseline) : [];

    /// <summary>HOME's copy now, in the terms its changes are measured in (<see cref="HomeLink.HomeAtLink"/>).</summary>
    public static HomeBaseline HomeBaselineOf(HomeEntity home) => HomeMatcher.Baseline(home.ToGameFormat() ?? home.Pokemon);

    /// <summary>
    /// The game copy brought up to date from HOME, in the game copy's own format: the bytes to put
    /// back in its slot, what came over and what the game could not take. Null with a reason.
    /// </summary>
    public static HomeGameCopy? RefreshedGameCopy(HomeEntity home, byte[] gameBytes, string? format,
        out IReadOnlyList<string> applied, out IReadOnlyList<string> leftOut, out string? refusal)
    {
        applied = [];
        leftOut = [];
        if (EntityBytes.Parse(gameBytes, format) is not { Species: > 0 } game)
        {
            refusal = "The game copy could not be read.";
            return null;
        }
        var refreshed = HomeGameRefresh.Build(home, game, out applied, out leftOut, out refusal);
        if (refreshed is null) return null;
        var copy = Copy(refreshed);
        // The bytes keep the game copy's own size (a box record stays one).
        return gameBytes.Length == refreshed.SIZE_STORED ? copy with { Data = copy.Data[..refreshed.SIZE_STORED] } : copy;
    }

    /// <summary>
    /// Writes an updated copy (<see cref="RefreshedGameCopy"/>) over the game copy in its own slot,
    /// in a box or in the party, surgically. An import would add a party member to the end of the
    /// party (refused when it is full, a second copy when it is not); this rewrites it where it is.
    /// </summary>
    public static bool WriteInPlace(ISaveEngineSession session, int box, int slot, HomeGameCopy copy, out string? refusal)
    {
        refusal = null;
        if (session is not SaveEngineSession engine)
        {
            // A ROM hack's own session: boxes take an import in place; its party is left alone.
            if (box != -1) return BankTransfers.TryImport(session, box, slot, copy.Data, out refusal, copy.Format);
            refusal = "This game's party can't be updated here: put the Pokémon in a box first.";
            return false;
        }
        var save = engine.SaveFile;
        if (EntityBytes.Parse(copy.Data, copy.Format, save.Context) is not { Species: > 0 } pk || pk.GetType() != save.PKMType)
        {
            refusal = "The updated copy is not in this game's format.";
            return false;
        }
        if (box == -1) pk.ResetPartyStats();
        pk.RefreshChecksum();
        engine.SetEntity(box, slot, pk);
        return true;
    }

    /// <summary>True when the game Pokémon is of the HOME Pokémon's evolution family.</summary>
    public static bool SameFamily(HomeEntity home, byte[] gameBytes, string? format) =>
        EntityBytes.Parse(gameBytes, format) is { Species: > 0 } pk && HomeMatcher.SameFamily(home.Pokemon, pk);

    public static HomeBaseline? BaselineOf(byte[] bytes, string? format) =>
        EntityBytes.Parse(bytes, format) is { Species: > 0 } pk ? HomeMatcher.Baseline(pk) : null;

    public static HomeMatchKind? Match(HomeEntity home, byte[] gameBytes, string? format) =>
        EntityBytes.Parse(gameBytes, format) is { Species: > 0 } pk ? HomeMatcher.Match(home, pk) : null;

    public static IReadOnlyList<HomeChange> Changes(HomeEntity home, byte[] gameBytes, string? format, HomeBaseline? baseline, HomeBaseline? homeAtLink = null) =>
        EntityBytes.Parse(gameBytes, format) is { Species: > 0 } pk ? HomeDiff.Compare(home, pk, baseline, homeAtLink) : [];

    /// <summary>
    /// The updated copy for HOME in <paramref name="target"/>'s format (a Switch save), built from
    /// HOME's record with the game copy's play on top. Null with a reason when it cannot be made.
    /// </summary>
    public static HomeGameCopy? UpdatedCopy(HomeEntity home, byte[] gameBytes, string? format, ISaveEngineSession target,
        out IReadOnlyList<string> notes, out string? refusal)
    {
        notes = [];
        if (target is not SaveEngineSession session)
        {
            refusal = "That save cannot take a HOME Pokémon.";
            return null;
        }
        if (EntityBytes.Parse(gameBytes, format) is not { Species: > 0 } game)
        {
            refusal = "The game copy could not be read.";
            return null;
        }
        var copy = HomeUpdateBuilder.Build(home, game, session.SaveFile.PKMType, out notes, out refusal);
        return copy is null ? null : Copy(copy);
    }

    /// <summary>
    /// Every (HOME Pokémon, game Pokémon) pair that is the same Pokémon, found through an index
    /// (tracker; encryption constant + PID; Gen 3–5 PID; Gen 1–2 trainer ID and species) so each game Pokémon is
    /// read once and only real candidates are compared.
    /// </summary>
    public static IReadOnlyList<(int Home, int Slot, HomeMatchKind Kind)> FindMatches(
        IReadOnlyList<HomeEntity> homes, IReadOnlyList<(byte[] Data, string? Format)> slots)
    {
        var parsed = slots.Select(s => EntityBytes.Parse(s.Data, s.Format)).ToArray();
        var byKey = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        void Index(string key, int i)
        {
            if (!byKey.TryGetValue(key, out var list)) byKey[key] = list = [];
            list.Add(i);
        }
        for (var i = 0; i < parsed.Length; i++)
        {
            if (parsed[i] is not { Species: > 0, IsEgg: false } pk) continue;
            if (pk is IHomeTrack { Tracker: not 0 } track) Index($"t:{track.Tracker:X16}", i);
            if (pk.Format >= 6) Index($"e:{pk.EncryptionConstant:X8}:{pk.PID:X8}", i);
            else if (pk.Format >= 3) Index($"p:{pk.PID:X8}", i);
            else Index($"v:{pk.TID16}:{pk.Species}", i);
        }
        var found = new List<(int, int, HomeMatchKind)>();
        for (var h = 0; h < homes.Count; h++)
        {
            var pk = homes[h].Pokemon;
            string[] keys =
            [
                $"t:{homes[h].Tracker:X16}",
                $"e:{pk.EncryptionConstant:X8}:{pk.PID:X8}",
                $"p:{pk.EncryptionConstant:X8}",
                $"v:{pk.TID16}:{pk.Species}",
            ];
            foreach (var i in keys.SelectMany(k => byKey.GetValueOrDefault(k) ?? []).Distinct())
                if (HomeMatcher.Match(homes[h], parsed[i]!) is { } kind) found.Add((h, i, kind));
        }
        return found;
    }

    /// <summary>The format a save holds its Pokémon in ("PK9"), or null for one PKForge does not open itself.</summary>
    public static string? FormatOf(ISaveEngineSession session) =>
        session is SaveEngineSession { SaveFile: var save } ? save.PKMType.Name : null;

    /// <summary>True when the save is a Switch game HOME exchanges with (where an updated copy can go).</summary>
    public static bool IsHomeGame(ISaveEngineSession session) =>
        session is SaveEngineSession { SaveFile: var save } && SwitchFormat(save.PKMType) != HomeGameDataFormat.None;

    /// <summary>
    /// The HOME game data a Switch format is held as, or None for any other format. PKHeX's own
    /// <see cref="PKH.GetType(Type)"/> also answers Sword/Shield's for Gen 3's format, which would
    /// take a Gen 3 save or Pokémon for a Switch one.
    /// </summary>
    public static HomeGameDataFormat SwitchFormat(Type type) => type == typeof(PK3) ? HomeGameDataFormat.None : PKH.GetType(type);

    /// <summary>A Pokémon's bytes (party size), format and nickname, as the rest of the app passes them.</summary>
    public static HomeGameCopy CopyOf(PKM pk) => Copy(pk);

    private static HomeGameCopy Copy(PKM pk)
    {
        var data = new byte[pk.SIZE_PARTY];
        pk.WriteDecryptedDataParty(data);
        return new(data, EntityBytes.FormatOf(pk), pk.Nickname);
    }
}
