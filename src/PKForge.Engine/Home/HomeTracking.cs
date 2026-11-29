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

    /// <summary>The identity history and the Poképark know a game's Pokémon by (its "soul").</summary>
    public static string? SoulOf(byte[] bytes, string? format) =>
        EntityBytes.Parse(bytes, format) is { Species: > 0 } pk ? PokemonHistoryService.Soul(pk) : null;

    /// <summary>True when the game Pokémon is of the HOME Pokémon's evolution family.</summary>
    public static bool SameFamily(HomeEntity home, byte[] gameBytes, string? format) =>
        EntityBytes.Parse(gameBytes, format) is { Species: > 0 } pk && HomeMatcher.SameFamily(home.Pokemon, pk);

    public static HomeBaseline? BaselineOf(byte[] bytes, string? format) =>
        EntityBytes.Parse(bytes, format) is { Species: > 0 } pk ? HomeMatcher.Baseline(pk) : null;

    public static HomeMatchKind? Match(HomeEntity home, byte[] gameBytes, string? format) =>
        EntityBytes.Parse(gameBytes, format) is { Species: > 0 } pk ? HomeMatcher.Match(home, pk) : null;

    public static IReadOnlyList<HomeChange> Changes(HomeEntity home, byte[] gameBytes, string? format, HomeBaseline? baseline) =>
        EntityBytes.Parse(gameBytes, format) is { Species: > 0 } pk ? HomeDiff.Compare(home, pk, baseline) : [];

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
    /// (tracker; encryption constant + PID; Gen 3–5 PID; Gen 1–2 trainer) so each game Pokémon is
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
            else Index($"v:{pk.TID16}:{pk.OriginalTrainerName.Trim()}", i);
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
                $"v:{pk.TID16}:{pk.OriginalTrainerName.Trim()}",
            ];
            foreach (var i in keys.SelectMany(k => byKey.GetValueOrDefault(k) ?? []).Distinct())
                if (HomeMatcher.Match(homes[h], parsed[i]!) is { } kind) found.Add((h, i, kind));
        }
        return found;
    }

    /// <summary>True when the save is a Switch game HOME exchanges with (where an updated copy can go).</summary>
    public static bool IsHomeGame(ISaveEngineSession session) =>
        session is SaveEngineSession { SaveFile: var save } && PKH.GetType(save.PKMType) != HomeGameDataFormat.None;

    private static HomeGameCopy Copy(PKM pk)
    {
        var data = new byte[pk.SIZE_PARTY];
        pk.WriteDecryptedDataParty(data);
        return new(data, EntityBytes.FormatOf(pk), pk.Nickname);
    }
}
