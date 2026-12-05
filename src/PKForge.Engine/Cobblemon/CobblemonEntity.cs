using PKForge.Domain;
using PKForge.Engine.RadicalRed;
using PKHeX.Core;

namespace PKForge.Engine.Cobblemon;

/// <summary>
/// A Cobblemon Pokémon in the Bank as Cobblemon saves it: its whole NBT compound, with the names of
/// the players it knows, so nothing Cobblemon keeps is lost while it waits there. The games read it
/// as the PK9 its entry shows. A Pokémon linked to HOME is banked as that PK9 instead, as HOME knows it.
/// </summary>
internal sealed class CobblemonEntity : IHackRecord
{
    public static readonly CobblemonEntity Instance = new();
    public const string Format = "COBBLEMON";
    private const string Game = "Cobblemon";

    string IHackRecord.Format => Format;
    string IHackRecord.Game => Game;

    /// <summary>No session reports this: a Cobblemon entry takes any game's Pokémon.</summary>
    string IHackRecord.SnapshotTag => "cobblemon-record";

    /// <summary>The record of a Pokémon: its compound and the names of its trainers.</summary>
    public static byte[] Pack(NbtCompound mon, IReadOnlyDictionary<string, string> players)
    {
        var record = new NbtCompound();
        record.Set("Pokemon", mon.CloneCompound());
        var names = new NbtCompound();
        var trainer = mon.GetString("PokemonOriginalTrainer");
        foreach (var (uuid, name) in players)
            if (string.Equals(uuid, trainer, StringComparison.OrdinalIgnoreCase)) names.SetString(uuid, name);
        record.Set("Players", names);
        return Nbt.Write(record, gzip: false, "cobblemon");
    }

    public static (NbtCompound Mon, Dictionary<string, string> Players)? Open(byte[] bytes)
    {
        if (bytes.Length < 4 || bytes[0] != (byte)NbtType.Compound || !Nbt.TryRead(bytes, out var root) || root?.GetCompound("Pokemon") is not { } mon || !mon.Has("Species"))
            return null;
        var players = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (root.GetCompound("Players") is { } names)
            foreach (var (uuid, tag) in names.Entries)
                if (tag is NbtString name) players[uuid] = name.Value;
        return (mon, players);
    }

    /// <summary>The Pokémon as the games read it (a PK9), or null.</summary>
    public static PK9? View(byte[] bytes)
    {
        if (Open(bytes) is not var (mon, players)) return null;
        PKM? pk;
        try { pk = CobblemonConverter.ToPkm(mon, new CobblemonNames(players)); }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or IndexOutOfRangeException or FormatException) { return null; }
        return pk as PK9 ?? (pk is null ? null : EntityConverter.ConvertToType(pk, typeof(PK9), out _) as PK9);
    }

    public bool Fits(byte[] bytes) => Open(bytes) is not null;

    public string? HomeRefusal(byte[] bytes) => null;

    public BankEntryInfo? Describe(byte[] bytes, string sourceName) =>
        View(bytes) is not { Species: > 0 } pk ? null
            : new BankEntryInfo(pk.Species, pk.Form, pk.IsShiny,
                pk.IsNicknamed ? pk.Nickname : GameInfo.GetStrings("en").specieslist[pk.Species],
                pk.CurrentLevel, 9, sourceName, Format, pk.HeldItem, EntitySprite.Traits(pk));

    public (bool IsEgg, int Gender, int Ball, int HeldItem)? Facts(byte[] bytes) =>
        View(bytes) is { Species: > 0 } pk ? (pk.IsEgg, pk.Gender, pk.Ball, pk.HeldItem) : null;

    public string? Soul(byte[] bytes) => View(bytes) is { Species: > 0 } pk ? PokemonHistoryService.Soul(pk) : null;

    public ISaveEngineSession? Host(byte[] bytes, string? displayName) =>
        Open(bytes) is var (mon, players) ? new SaveEngineSession(SAVCobblemon.Holding(mon, players), displayName) : null;

    /// <summary>EXP and friendship added to the compound itself (the Poképark daycare, a Pokéwalker walk).</summary>
    public (byte[] Data, int LevelBefore, int LevelAfter, uint Exp, int Friendship)? Grow(byte[] bytes, uint exp, int friendship, Func<int, int>? maxLevel)
    {
        if (Open(bytes) is not var (mon, players) || View(bytes) is not { Species: > 0, IsEgg: false } pk) return null;
        var before = pk.CurrentLevel;
        var growth = pk.PersonalInfo.EXPGrowth;
        var cap = Experience.GetEXP((byte)HackMon.LevelCap(maxLevel, before), growth);
        var (gained, closer) = HackMon.Gain(pk.EXP, pk.CurrentFriendship, exp, friendship, cap);
        if (gained == 0 && closer == 0) return (bytes, before, before, 0, 0);
        pk.EXP += gained;
        pk.CurrentFriendship = (byte)Math.Min(255, pk.CurrentFriendship + closer);
        pk.Stat_Level = Experience.GetLevel(pk.EXP, growth);
        pk.ResetPartyStats();
        pk.RefreshChecksum();
        var grown = CobblemonConverter.ToCobblemon(pk, mon, mon.GetInt("cobblemon:data_version", 2));
        return (Pack(grown, players), before, pk.CurrentLevel, gained, closer);
    }

    public CfruTraveler.Reading? Read(byte[] bytes, GameVersion origin, out string? refusal)
    {
        refusal = null;
        if (Open(bytes) is not var (mon, _) || View(bytes) is not { Species: > 0 } pk) return null;
        // Kept as it was, so it goes back into Cobblemon exactly as it left.
        CobblemonOriginals.Store.Keep(pk.EncryptionConstant, pk.PID, mon);
        return new CfruTraveler.Reading(pk, null, []);
    }
}
