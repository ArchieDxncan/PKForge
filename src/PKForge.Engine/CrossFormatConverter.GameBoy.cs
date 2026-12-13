using System.Diagnostics.CodeAnalysis;
using PKHeX.Core;

namespace PKForge.Engine;

/// <summary>
/// A Game Boy Pokémon into Gen 3-6. There was never an official route, so it comes in the way the
/// remakes of its own games would have met it. A Gen 1 Pokémon is a FireRed Pokémon, met where Red,
/// Blue and Yellow have it (PKHeX keeps their encounters by FireRed/LeafGreen's place numbers). A
/// Gen 2 Pokémon is a HeartGold one, met where Gold, Silver and Crystal have it, matched by place
/// name (a Gen 2 Pokémon bound for Gen 3 only keeps its place when it was met in Kanto). From there
/// it goes on as any FireRed or HeartGold Pokémon does: Pal Park, Poké Transfer.
/// <para>
/// Gen 7 onwards keeps the official Virtual Console route (<see cref="Convert"/> takes it as it is).
/// A copy already brought to Gen 3-6 is taken back to its Game Boy self first, through
/// Pokémon History, so it arrives there a Gen 1 or Gen 2 Pokémon (<see cref="PokemonHistoryService"/>).
/// </para>
/// </summary>
public static partial class CrossFormatConverter
{
    /// <summary>Gold/Silver/Crystal place names HeartGold/SoulSilver call by another name.</summary>
    private static readonly Dictionary<string, string> GscToHgss = new(StringComparer.Ordinal)
    {
        ["Tin Tower"] = "Bell Tower",
        ["Silver Cave"] = "Mt. Silver Cave",
        ["Underground"] = "Goldenrod Tunnel",
    };

    // FireRed/LeafGreen's places start here in Gen 3's numbering (Hoenn's come before them).
    private const int FireRedPlaces = 88;

    [UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "PKM subclasses are preserved: PKHeX.Core is consumed whole and every entity type is referenced by EntityBlank.")]
    private static TransferConversion? FromGameBoy(PKM source, SaveFile target, out string? refusal)
    {
        refusal = ExplainImpossible(source, target);
        if (refusal is not null) return null;

        var viaGen4 = source is PK2 && target.Generation >= 4;
        var version = viaGen4 ? GameVersion.HG : GameVersion.FR;
        var language = target.Language is > 0 and <= (int)LanguageID.ChineseT ? (LanguageID)target.Language : LanguageID.English;
        var entrySave = BlankSaveFile.Get(version, target.OT, language);
        var entry = ConvertDirect(source, entrySave, out refusal);
        if (entry is null) return null;

        var pk = entry.Entity;
        // The field copy's notes on origin and place no longer apply: those are set here.
        var notes = entry.Warnings.Where(w => !w.StartsWith("No official route", StringComparison.Ordinal)
            && !w.StartsWith("Origin game", StringComparison.Ordinal)
            && !w.StartsWith("Met location", StringComparison.Ordinal)
            && !w.StartsWith("Ball #0", StringComparison.Ordinal)).ToList();
        notes.Insert(0, MeetAsRemake(source, pk, version));
        pk.RefreshChecksum();
        if (pk.GetType() == target.PKMType)
            return new TransferConversion(ReceivedBy(pk, target), entry.Backwards, notes);

        // On from FireRed or HeartGold the official way.
        PKM? forward;
        EntityConverterResult result;
        lock (HandlerStamp)
        {
            RecentTrainerCache.SetRecentTrainer(target);
            forward = EntityConverter.ConvertToType(pk, target.PKMType, out result);
        }
        if (forward is null || result is not EntityConverterResult.Success)
            return ConvertDirect(source, target, out refusal);
        notes.Add(pk is PK3 ? "Then on through Pal Park and the official transfers." : "Then on through Poké Transfer and the official transfers.");
        return new TransferConversion(ReceivedBy(forward, target), entry.Backwards, notes);
    }

    /// <summary>
    /// Gives the FireRed or HeartGold copy (<paramref name="pk"/>) the origin and met data of its Game
    /// Boy self: Crystal's own record when it kept one, else the encounter PKHeX finds for it (Red,
    /// Blue, Yellow, Gold and Silver record no place). Returns the note saying so.
    /// </summary>
    private static string MeetAsRemake(PKM source, PKM pk, GameVersion version)
    {
        ushort? place;
        byte level;
        string how;
        if (source is PK2 { CaughtData: not 0 } crystal)
        {
            (place, level, how) = (Place(crystal.MetLocation, pk), crystal.MetLevel, "as Crystal recorded it");
        }
        else
        {
            var found = new LegalityAnalysis(source).EncounterMatch;
            place = found.Location is 0 ? null : source is PK1 ? found.Location : Place(found.Location, pk);
            (level, how) = (found.LevelMin, "from its game's encounters, as that game records no place");
        }

        pk.Version = version;
        pk.Ball = (byte)PokeBall;
        pk.FatefulEncounter = false;
        pk.EggLocation = 0;
        if (level > 0) pk.MetLevel = Math.Min(level, pk.CurrentLevel);
        if (pk.Format >= 4 && pk.MetDate is null) pk.MetDate = DateOnly.FromDateTime(DateTime.Today);
        var game = GameInfo.GetVersionName(version);
        if (place is not { } at)
            return $"Recorded as a {game} Pokémon; where it was met has no place there.";
        pk.MetLocation = at;
        return $"Recorded as a {game} Pokémon met at {LocationNames.Of(pk, at)}, Lv. {pk.MetLevel} ({how}).";
    }

    /// <summary>A Gold/Silver/Crystal place in <paramref name="pk"/>'s game, by name; null when it has none.</summary>
    private static ushort? Place(int gscPlace, PKM pk)
    {
        var names = Strings.Value.Gen2.Met0;
        if (gscPlace <= 0 || gscPlace >= names.Length) return null;
        var name = GscToHgss.GetValueOrDefault(names[gscPlace], names[gscPlace]);
        var (places, first) = pk.Format == 3 ? (Strings.Value.Gen3.Met0, FireRedPlaces) : (Strings.Value.Gen4.Met0, 1);
        for (var i = first; i < places.Length; i++)
            if (places[i] == name) return (ushort)i;
        return null;
    }

    /// <summary>What the identity trail keeps of a Game Boy Pokémon brought into Gen 3-6: its exact
    /// Game Boy bytes, under this prefix, linked to the identity it landed with.</summary>
    public const string GameBoyMarkPrefix = "gameboy:";

    /// <summary>The trail entry that remembers <paramref name="pk"/> as it was on the Game Boy.</summary>
    public static string GameBoyMark(GBPKM pk)
    {
        ArgumentNullException.ThrowIfNull(pk);
        var data = new byte[pk.SIZE_PARTY];
        pk.WriteDecryptedDataParty(data);
        return $"{GameBoyMarkPrefix}{EntityBytes.FormatOf(pk)}:{System.Convert.ToHexString(data)}";
    }

    /// <summary>The Game Boy Pokémon one of <paramref name="identities"/> remembers, or null.</summary>
    public static PKM? GameBoyOrigin(IEnumerable<string> identities)
    {
        foreach (var identity in identities)
        {
            if (!identity.StartsWith(GameBoyMarkPrefix, StringComparison.Ordinal)) continue;
            var parts = identity[GameBoyMarkPrefix.Length..].Split(':');
            if (parts.Length != 2) continue;
            try
            {
                if (EntityBytes.Parse(System.Convert.FromHexString(parts[1]), parts[0]) is GBPKM { Species: > 0 } gb) return gb;
            }
            catch (FormatException) { }
        }
        return null;
    }

    /// <summary>
    /// A Pokémon that came from a Game Boy game, bound for Gen 7 or later from Gen 3-6: it goes the
    /// official Virtual Console way from its Game Boy self (<paramref name="original"/>), so it is still
    /// a Red/Blue/Yellow or Gold/Silver/Crystal Pokémon there, with what it did since on top (its
    /// species, level, moves, EVs, nickname, held item and friendship, as <paramref name="plain"/>,
    /// the ordinary conversion, has them). Null when the Virtual Console route has no way there.
    /// </summary>
    public static TransferConversion? FromGameBoyOrigin(PKM original, TransferConversion plain, SaveFile target)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(plain);
        ArgumentNullException.ThrowIfNull(target);
        if (original is not GBPKM || target.Generation < 7) return null;
        var vc = ConvertDirect(original, target, out _);
        if (vc is null || vc.Backwards) return null;
        var pk = vc.Entity;
        var now = plain.Entity;
        if (pk.Species != now.Species || pk.Form != now.Form)
        {
            if (!target.Personal.IsPresentInGame(now.Species, now.Form)) return null;
            var slot = pk.AbilityNumber switch { 4 => 2, 2 => 1, _ => 0 };
            pk.Species = now.Species;
            pk.Form = now.Form;
            pk.RefreshAbility(slot);
        }
        pk.EXP = now.EXP;
        pk.IsNicknamed = now.IsNicknamed;
        pk.Nickname = now.Nickname;
        if (!pk.IsNicknamed) pk.ClearNickname();
        Span<ushort> moves = [now.Move1, now.Move2, now.Move3, now.Move4];
        if (moves[0] != 0)
        {
            pk.SetMoves(moves);
            (pk.Move1_PPUps, pk.Move2_PPUps, pk.Move3_PPUps, pk.Move4_PPUps) = (now.Move1_PPUps, now.Move2_PPUps, now.Move3_PPUps, now.Move4_PPUps);
        }
        (pk.EV_HP, pk.EV_ATK, pk.EV_DEF, pk.EV_SPA, pk.EV_SPD, pk.EV_SPE) = (now.EV_HP, now.EV_ATK, now.EV_DEF, now.EV_SPA, now.EV_SPD, now.EV_SPE);
        pk.HeldItem = now.HeldItem;
        pk.OriginalTrainerFriendship = Math.Max(pk.OriginalTrainerFriendship, now.OriginalTrainerFriendship);
        pk.ResetPartyStats();
        pk.HealPP();
        pk.RefreshChecksum();
        var game = GameInfo.GetVersionName(pk.Version);
        return new TransferConversion(pk, false,
            [$"Still the {game} Pokémon it was: it went the official Virtual Console way from its Game Boy self, keeping its level, moves, EVs, nickname and held item."]);
    }
}
