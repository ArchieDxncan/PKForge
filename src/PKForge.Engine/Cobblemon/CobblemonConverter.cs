using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using PKHeX.Core;

namespace PKForge.Engine.Cobblemon;

/// <summary>How a Cobblemon Pokémon names its trainer: a player's UUID, read through the server's
/// user cache when it has it.</summary>
public sealed class CobblemonNames
{
    private readonly Dictionary<string, string> _players = new(StringComparer.OrdinalIgnoreCase);

    public static CobblemonNames None { get; } = new();

    public CobblemonNames(IEnumerable<KeyValuePair<string, string>>? players = null)
    {
        if (players is null) return;
        foreach (var (uuid, name) in players)
            if (!string.IsNullOrWhiteSpace(uuid) && !string.IsNullOrWhiteSpace(name)) _players[uuid.Trim()] = name.Trim();
    }

    public IReadOnlyDictionary<string, string> Players => _players;

    public string? Player(string uuid) => _players.GetValueOrDefault(uuid.Trim());
}

/// <summary>
/// Cobblemon's Pokémon (an NBT compound, as Cobblemon saves it) to and from PKHeX's: PK9, or PA8/PA9
/// for a Pokémon from Legends: Arceus or Legends: Z-A. Reads all four kinds of met data a Pokémon can
/// carry (a Transporter 1 record, Cobblemon's own, the CobbleExtraData side mod's, none at all) and
/// writes back what Transporter 1 and the side mod read, so the old tools still work.
/// <para>
/// A Pokémon caught in Cobblemon reaches the games as one received in a link trade from a game they do
/// not know: origin game 0 (as Transporter 1 left it), met location "a link trade". Nothing about it is
/// invented beyond what the games need: its identity (PID, encryption constant, trainer ID) is made
/// from its own UUID, so the same Pokémon is always the same Pokémon.
/// </para>
/// </summary>
public static class CobblemonConverter
{
    /// <summary>Transporter 1's met location for Cobblemon catches it knew nothing about.</summary>
    public const string LovelyPlace = "a lovely place";

    /// <summary>"A Link Trade": where a Pokémon from the games is met when its record names no place.</summary>
    private const ushort LinkTrade = Locations.LinkTrade6NPC;

    /// <summary>"A distant land" (Gen 6 on): where a Cobblemon catch is met in the games.</summary>
    public const ushort DistantLand = 30007;

    /// <summary>"A Link Trade (Egg)": where one that left a game as an egg (Transporter 1's IsEgg) was received and hatched.</summary>
    private const ushort EggTrade = Locations.LinkTrade6;
    private static readonly string[] Stats = ["hp", "attack", "defence", "special_attack", "special_defence", "speed"];

    // ---- Cobblemon to the games --------------------------------------------------------------

    /// <summary>The Pokémon as PKHeX holds it; null when it is no species the games have.</summary>
    public static PKM? ToPkm(NbtCompound mon, CobblemonNames? names = null)
    {
        names ??= CobblemonNames.None;
        var species = CobblemonTables.Species(mon.GetString("Species") ?? "");
        if (species is 0 or > (ushort)PKHeX.Core.Species.MAX_COUNT - 1) return null;
        var pd = mon.GetCompound("PersistentData");
        var record = Transporter1Record(pd);
        var origin = OriginGame(pd);

        PKM pk = origin switch
        {
            GameVersion.PLA => new PA8 { Version = GameVersion.PLA },
            GameVersion.ZA => new PA9 { Version = GameVersion.ZA },
            _ => new PK9(),
        };
        pk.Species = species;
        pk.Form = FormOf(mon, species);
        var personal = pk.PersonalInfo;

        // Identity: Transporter 1's record, else made from the Pokémon's UUID and its trainer's.
        var trainer = mon.GetString("PokemonOriginalTrainer") ?? "";
        var trainerType = mon.GetString("PokemonOriginalTrainerType") ?? "NONE";
        var uuid = UuidBytes(mon);
        var seed = SHA256.HashData(uuid);
        if (record is not null)
        {
            pk.EncryptionConstant = (uint)(record.GetNumber("EncryptionConstant") ?? BitConverter.ToUInt32(seed, 0));
            pk.PID = (uint)(record.GetNumber("PID") ?? BitConverter.ToUInt32(seed, 4));
            pk.TID16 = (ushort)(record.GetNumber("TID") ?? 0);
            pk.SID16 = (ushort)(record.GetNumber("SID") ?? 0);
            pk.OriginalTrainerName = Trim(record.GetString("OriginalTrainer") ?? TrainerName(trainer, trainerType, names), pk);
            pk.OriginalTrainerGender = (byte)record.GetInt("OriginalTrainerGender");
            pk.Language = record.GetNumber("Language") is { } language and > 0 ? (int)language : (int)LanguageID.English;
        }
        else
        {
            pk.EncryptionConstant = BitConverter.ToUInt32(seed, 0);
            pk.PID = BitConverter.ToUInt32(seed, 4);
            var name = TrainerName(trainer, trainerType, names);
            // Transporter 1's trainer ID: its trainer's name, so every Pokémon of one player shares it.
            // A trainer whose name is not known gets one from the Pokémon's own UUID.
            if (TransporterIds(name, trainerType, names, trainer) is var (tid, sid))
            {
                pk.TID16 = tid;
                pk.SID16 = sid;
            }
            else
            {
                pk.TID16 = BitConverter.ToUInt16(seed, 12);
                pk.SID16 = BitConverter.ToUInt16(seed, 14);
            }
            pk.OriginalTrainerName = Trim(name, pk);
            pk.OriginalTrainerGender = 0;
            pk.Language = (int)LanguageID.English;
        }
        MatchShiny(pk, mon.GetBool("Shiny"));
        // A form only older games have (a cosplay Pikachu): carried, to be that form again in those games.
        if (pk.Form == 0 && CobblemonTables.OlderForm(species, CobblemonFormId(mon, species)) is { } older)
            CarriedForms.Keep(pk, new CarriedForm(species, older.Name));

        pk.Gender = CobblemonTables.GenderFrom(mon.GetString("Gender"));
        if (pk.Gender == 2 && personal.Genderless is false) pk.Gender = (byte)(personal.OnlyFemale ? 1 : 0);
        pk.Nature = CobblemonTables.NatureFrom(mon.GetString("Nature"));
        pk.StatAlignment = mon.GetString("MintedNature") is { } minted ? CobblemonTables.NatureFrom(minted)
            : record?.GetString("StatNature") is { } stat ? NatureOf(stat, pk.Nature) : pk.Nature;
        pk.Ball = (byte)CobblemonTables.BallFrom(mon.GetString("CaughtBall"));
        pk.HeldItem = HeldItem(mon) is var item && item <= ushort.MaxValue ? (ushort)item : (ushort)0;

        // Level first: experience on Cobblemon's curves, which are the games'.
        var level = Math.Clamp(mon.GetInt("Level", 1), 1, 100);
        var growth = personal.EXPGrowth;
        var exp = (uint)Math.Max(0, mon.GetInt("Experience"));
        pk.EXP = Experience.GetLevel(exp, growth) == level ? exp : Experience.GetEXP((byte)level, growth);

        ReadStats(mon, pk);
        ReadMoves(mon, pk);
        ReadAbility(mon, pk, record);

        // Friendship: Cobblemon has one, the games two.
        var friendship = (byte)Math.Clamp(mon.GetInt("Friendship"), 0, 255);
        pk.OriginalTrainerFriendship = friendship;
        if (pk is ITeraType tera)
        {
            tera.TeraTypeOriginal = CobblemonTables.TeraTypeFrom(mon.GetString("TeraType"));
            tera.TeraTypeOverride = (MoveType)TeraTypeUtil.OverrideNone;
        }
        if (pk is IAlpha alpha) alpha.IsAlpha = mon.GetBool("Alpha");
        if (pk is IScaledSize size)
        {
            size.HeightScalar = (byte)(record?.GetNumber("Height") ?? seed[8]);
            size.WeightScalar = (byte)(record?.GetNumber("Weight") ?? seed[9]);
        }
        if (pk is IScaledSize3 scale) scale.Scale = (byte)(record?.GetNumber("Scale") ?? seed[10]);
        if (pk is IAppliedMarkings7 markings && mon.GetList("Markings") is { } marks6)
            for (var i = 0; i < Math.Min(6, marks6.Count); i++)
                markings.SetMarking(i, (MarkingColor)Math.Clamp(Number(marks6[i]), 0, 2));

        ReadRibbons(mon, pk, record);
        ReadNickname(mon, pk);
        ReadMet(mon, pk, record, origin);
        if (record is not null) ReadRecord(record, pk);
        else pk.CurrentHandler = 0;
        ReadEgg(mon.GetCompound("PersistentData"), pk, origin is null);

        pk.RefreshChecksum();
        if (pk.Format >= 8 && pk is IHandlerUpdate) { /* untraded: no handler to name */ }
        pk.ResetPartyStats();
        var health = mon.GetInt("Health", -1);
        if (health >= 0) pk.Stat_HPCurrent = Math.Min(health, pk.Stat_HPMax);
        pk.RefreshChecksum();
        return pk;
    }

    /// <summary>The Transporter 1 record in a Pokémon's persistent data (its PKHeX identity), or null.</summary>
    public static NbtCompound? Transporter1Record(NbtCompound? pd) =>
        pd is not null && (pd.Has("EncryptionConstant") || pd.Has("PID")) && (pd.Has("TID") || pd.Has("OriginalTrainer")) ? pd : null;

    /// <summary>The game a Pokémon came from, from Transporter 1's record; null for a Cobblemon catch.</summary>
    public static GameVersion? OriginGame(NbtCompound? pd)
    {
        var origin = pd?.GetString("OriginGame");
        if (string.IsNullOrWhiteSpace(origin) || origin.Equals("Cobblemon", StringComparison.OrdinalIgnoreCase) || origin.Equals("any", StringComparison.OrdinalIgnoreCase))
            return null;
        if (Transporter1Record(pd) is null) return null;
        if (!Enum.TryParse<GameVersion>(origin, ignoreCase: true, out var game) || game == 0) return null;
        return game;
    }

    /// <summary>A Pokémon caught in Cobblemon, as the games hold it: no game of origin, met in a distant land
    /// (a link trade, as earlier versions of PKForge gave it).</summary>
    public static bool IsCobblemonCatch(PKM pk) => pk.Version == 0 && pk.MetLocation is DistantLand or LinkTrade or EggTrade && pk.Format >= 8;

    /// <summary>Where a Cobblemon catch was met, for its summary: "Cobblemon", with the biome when it is known.</summary>
    public static string MetPlace(PKM pk) =>
        CobblemonOriginals.Find(pk) is { } mon && CobblemonMetOf(mon) is { } met ? $"Cobblemon · {met.BiomeName}" : "Cobblemon";

    /// <summary>Where and when a Cobblemon Pokémon was met in Cobblemon: Cobblemon's own met data, else
    /// the side mod's. Null when it has none (an old catch, or Transporter 1's "a lovely place").</summary>
    public static CobblemonMet? CobblemonMetOf(NbtCompound mon)
    {
        if (mon.GetCompound("PokemonMetData") is { } native && native.GetString("biome") is { Length: > 0 } biome)
            return new CobblemonMet(biome, ParseDate(native.GetString("date")), native.GetInt("level"), native.GetString("variant"));
        var pd = mon.GetCompound("PersistentData");
        var location = pd?.GetString("MetLocation");
        if (location is null || location.Equals(LovelyPlace, StringComparison.OrdinalIgnoreCase) || ushort.TryParse(location, out _))
            return null;
        return new CobblemonMet(location, ParseDate(pd!.GetString("MetDate")), pd.GetInt("MetLevel"), null);
    }

    /// <summary>
    /// True when <paramref name="mon"/> has the side mod's met data but not Cobblemon's own, which is what
    /// Cobblemon's summary shows ("Met in Plains on 5/5/2025 at Lv.12."): <see cref="AddNativeMet"/> would add it.
    /// </summary>
    public static bool LacksNativeMet(NbtCompound mon) =>
        !mon.Has("PokemonMetData") && CobblemonMetOf(mon) is { Date: not null } met && IsVanillaBiome(met.Biome);

    /// <summary>
    /// Adds Cobblemon's own met data (biome, date, level, variant) from the side mod's, so Cobblemon's summary
    /// shows where and when it was met. Only for a Minecraft biome: Cobblemon refuses a Pokémon whose biome its
    /// world does not have, and a modded biome may be missing from the world it is moved to. True when added.
    /// </summary>
    public static bool AddNativeMet(NbtCompound mon, int fallbackLevel = 0)
    {
        if (!LacksNativeMet(mon) || CobblemonMetOf(mon) is not { Date: { } date } met) return false;
        var level = met.Level > 0 ? met.Level : fallbackLevel > 0 ? fallbackLevel : Math.Max(1, mon.GetInt("Level", 1));
        var native = new NbtCompound();
        native.SetString("biome", met.Biome);
        native.SetString("date", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        native.SetInt("level", level);
        native.SetString("variant", met.Variant ?? "standard");
        mon.Set("PokemonMetData", native);
        return true;
    }

    /// <summary>A biome every Minecraft world has: "minecraft:plains", not a mod's.</summary>
    private static bool IsVanillaBiome(string biome) =>
        biome.StartsWith("minecraft:", StringComparison.Ordinal) && biome.Length > "minecraft:".Length
        && biome["minecraft:".Length..].All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '/' or '.' or '-');

    /// <summary>
    /// A Pokémon back in Cobblemon from a game keeps the origin Cobblemon kept for it: its origin game,
    /// where, when and at what level it was met, and its egg. The same Pokémon has only one origin; a
    /// different one comes from a game that could not hold it (a Cobblemon catch in X or Y is "from Y",
    /// met in a link trade) and is never written back over the real one.
    /// </summary>
    public static void KeepOrigin(PKM pk, NbtCompound original, CobblemonNames? names = null)
    {
        if (ToPkm(original, names) is not { } was) return;
        pk.Version = was.Version;
        pk.MetLocation = was.MetLocation;
        pk.MetLevel = was.MetLevel;
        pk.MetDate = was.MetDate;
        pk.EggLocation = was.EggLocation;
        pk.EggMetDate = was.EggMetDate;
    }

    private static void ReadMet(NbtCompound mon, PKM pk, NbtCompound? record, GameVersion? origin)
    {
        if (origin is { } game && record is not null)
        {
            pk.Version = game;
            pk.MetLocation = ushort.TryParse(record.GetString("MetLocation"), out var location) ? location
                : (ushort)(record.GetNumber("MetLocation") ?? LinkTrade);
            pk.MetLevel = (byte)Math.Clamp(record.GetInt("MetLevel", pk.CurrentLevel), 0, 100);
            pk.MetDate = ParseDate(record.GetString("MetDate"));
            return;
        }
        // A Cobblemon catch: met in a distant land, from a game the games do not know.
        var met = CobblemonMetOf(mon);
        pk.Version = 0;
        pk.MetLocation = DistantLand;
        pk.MetLevel = (byte)Math.Clamp(met is { Level: > 0 } ? met.Level : pk.CurrentLevel, 1, 100);
        // No date when Cobblemon kept none: never one made up (the same file reads the same every day).
        pk.MetDate = met?.Date;
    }

    /// <summary>
    /// The link trade as Transporter 1's IsEgg says: a Pokémon that left its game as an egg hatched away
    /// from it, so it was received as an egg in a link trade and hatched there at level 1 (where it was
    /// received stays, when its game said). Any other Cobblemon Pokémon was met in a link trade, no egg.
    /// </summary>
    private static void ReadEgg(NbtCompound? pd, PKM pk, bool cobblemonCatch)
    {
        if (pd?.GetBool("IsEgg") == true)
        {
            pk.IsEgg = false;
            if (pk.EggLocation == 0) pk.EggLocation = EggTrade;
            pk.EggMetDate ??= pk.MetDate;
            pk.MetLocation = EggTrade;
            pk.MetLevel = 1;
            return;
        }
        if (!cobblemonCatch) return;
        pk.EggLocation = 0;
        pk.EggMetDate = null;
    }

    private static void ReadRecord(NbtCompound record, PKM pk)
    {
        pk.FatefulEncounter = record.GetBool("FatefulEncounter");
        if (pk is IHomeTrack home && record.GetNumber("HomeTracker") is { } tracker) home.Tracker = (ulong)tracker;
        pk.PokerusStrain = record.GetInt("PokerusStrain");
        pk.PokerusDays = record.GetInt("PokerusDays");
        if (record.GetString("EggLocation") is { } egg && ushort.TryParse(egg, out var eggLocation) && eggLocation != 0)
        {
            pk.EggLocation = eggLocation;
            pk.EggMetDate = ParseDate(record.GetString("EggDate"));
        }
        if (record.GetString("HandlingTrainerName") is { Length: > 0 } handler)
        {
            pk.HandlingTrainerName = Trim(handler, pk);
            pk.HandlingTrainerGender = (byte)record.GetInt("HandlingTrainerGender");
            pk.CurrentHandler = (byte)Math.Clamp(record.GetInt("CurrentHandler"), 0, 1);
            // Cobblemon's one friendship is the current trainer's: the handler's when it has one.
            pk.HandlingTrainerFriendship = pk.CurrentHandler == 1 ? pk.OriginalTrainerFriendship : (byte)record.GetInt("HandlingTrainerFriendship");
        }
        else pk.CurrentHandler = 0;
        if (pk is IMemoryOT memory && record.GetCompound("Memories") is { } memories)
        {
            memory.OriginalTrainerMemory = (byte)memories.GetInt("MemoryType");
            memory.OriginalTrainerMemoryIntensity = (byte)memories.GetInt("MemoryIntensity");
            memory.OriginalTrainerMemoryFeeling = (byte)memories.GetInt("MemoryFeeling");
            memory.OriginalTrainerMemoryVariable = (ushort)memories.GetInt("MemoryVariable");
        }
        pk.RelearnMove1 = (ushort)record.GetInt("RelearnMove1");
        pk.RelearnMove2 = (ushort)record.GetInt("RelearnMove2");
        pk.RelearnMove3 = (ushort)record.GetInt("RelearnMove3");
        pk.RelearnMove4 = (ushort)record.GetInt("RelearnMove4");
        if (pk is ITechRecord tr && record.Get("RelearnFlags") is { } flags)
        {
            var values = Numbers(flags);
            for (var i = 0; i < Math.Min(values.Count, tr.Permit.RecordCountUsed); i++)
                tr.SetMoveRecordFlag(i, values[i] != 0);
        }
    }

    private static void ReadStats(NbtCompound mon, PKM pk)
    {
        var ivs = mon.GetCompound("IVs");
        var hyper = ivs?.GetCompound("HyperTrained");
        if (ivs?.GetCompound("Base") is { } baseIvs) ivs = baseIvs;
        var evs = mon.GetCompound("EVs");
        if (evs?.GetCompound("Base") is { } baseEvs) evs = baseEvs;
        Span<int> iv = stackalloc int[6];
        Span<int> ev = stackalloc int[6];
        for (var i = 0; i < 6; i++)
        {
            iv[i] = Math.Clamp(ivs?.GetInt("cobblemon:" + Stats[i]) ?? 0, 0, 31);
            ev[i] = Math.Clamp(evs?.GetInt("cobblemon:" + Stats[i]) ?? 0, 0, 252);
        }
        pk.IV_HP = iv[0]; pk.IV_ATK = iv[1]; pk.IV_DEF = iv[2]; pk.IV_SPA = iv[3]; pk.IV_SPD = iv[4]; pk.IV_SPE = iv[5];
        pk.EV_HP = ev[0]; pk.EV_ATK = ev[1]; pk.EV_DEF = ev[2]; pk.EV_SPA = ev[3]; pk.EV_SPD = ev[4]; pk.EV_SPE = ev[5];
        if (pk is IHyperTrain ht && hyper is not null)
        {
            ht.HT_HP = hyper.Has("cobblemon:hp");
            ht.HT_ATK = hyper.Has("cobblemon:attack");
            ht.HT_DEF = hyper.Has("cobblemon:defence");
            ht.HT_SPA = hyper.Has("cobblemon:special_attack");
            ht.HT_SPD = hyper.Has("cobblemon:special_defence");
            ht.HT_SPE = hyper.Has("cobblemon:speed");
        }
    }

    private static void ReadMoves(NbtCompound mon, PKM pk)
    {
        var moves = new ushort[4];
        var ups = new int[4];
        var pp = new int[4];
        var n = 0;
        foreach (var entry in mon.GetList("MoveSet")?.Items.OfType<NbtCompound>() ?? [])
        {
            var move = CobblemonTables.Move(entry.GetString("MoveName"));
            if (move == 0 || n == 4 || moves.Contains(move)) continue;
            moves[n] = move;
            ups[n] = Math.Clamp(entry.GetInt("RaisedPPStages"), 0, 3);
            pp[n] = entry.GetInt("MovePP", -1);
            n++;
        }
        pk.Move1 = moves[0]; pk.Move2 = moves[1]; pk.Move3 = moves[2]; pk.Move4 = moves[3];
        pk.Move1_PPUps = ups[0]; pk.Move2_PPUps = ups[1]; pk.Move3_PPUps = ups[2]; pk.Move4_PPUps = ups[3];
        pk.Move1_PP = Pp(pk, 0, moves[0], ups[0], pp[0]);
        pk.Move2_PP = Pp(pk, 1, moves[1], ups[1], pp[1]);
        pk.Move3_PP = Pp(pk, 2, moves[2], ups[2], pp[2]);
        pk.Move4_PP = Pp(pk, 3, moves[3], ups[3], pp[3]);
    }

    private static int Pp(PKM pk, int index, ushort move, int ups, int stored)
    {
        if (move == 0) return 0;
        var max = pk.GetMovePP(move, ups);
        return stored < 0 ? max : Math.Min(stored, max);
    }

    private static void ReadAbility(NbtCompound mon, PKM pk, NbtCompound? record)
    {
        var ability = CobblemonTables.Ability(mon.GetCompound("Ability")?.GetString("AbilityName"));
        var personal = pk.PersonalInfo;
        if (ability == 0) ability = personal.GetAbilityAtIndex(0);
        pk.Ability = ability;
        var index = personal.GetIndexOfAbility(ability);
        pk.AbilityNumber = index >= 0 ? 1 << index
            : record?.GetNumber("AbilityNumber") is { } number and (1 or 2 or 4) ? (int)number : 1;
    }

    private static void ReadRibbons(NbtCompound mon, PKM pk, NbtCompound? record)
    {
        if (pk is not IRibbonIndex ribbons) return;
        foreach (var mark in mon.GetList("Marks")?.Items.OfType<NbtString>() ?? [])
            if (CobblemonTables.Mark(mark.Value) is var index and >= 0) ribbons.SetRibbon(index);
        if (record?.Get("Ribbons") is { } saved)
            foreach (var index in Numbers(saved))
                if (index >= 0 && Enum.IsDefined((RibbonIndex)index)) ribbons.SetRibbon(index);
        if (pk is IRibbonSetAffixed affixed)
            affixed.AffixedRibbon = mon.GetString("ActiveMark") is { } active && CobblemonTables.Mark(active) is var a and >= 0 ? (sbyte)a : (sbyte)-1;
    }

    private static void ReadNickname(NbtCompound mon, PKM pk)
    {
        var nickname = NicknameText(mon.Get("Nickname"));
        var speciesName = SpeciesName.GetSpeciesNameGeneration(pk.Species, pk.Language, pk.Format);
        if (string.IsNullOrWhiteSpace(nickname) || nickname == speciesName
            || nickname.Equals(SpeciesName.GetSpeciesName(pk.Species, (int)LanguageID.English), StringComparison.OrdinalIgnoreCase))
        {
            pk.ClearNickname();
            return;
        }
        pk.Nickname = Trim(nickname, pk, nickname: true);
        pk.IsNicknamed = true;
    }

    // ---- The games to Cobblemon --------------------------------------------------------------

    /// <summary>
    /// The Pokémon as Cobblemon saves it. <paramref name="template"/> is the Cobblemon compound it
    /// had before (its own slot, or the one kept when it left Cobblemon): every value the games cannot
    /// hold comes from it unchanged, and only what PKHeX's data says differently is written over it.
    /// </summary>
    public static NbtCompound ToCobblemon(PKM pk, NbtCompound? template, int dataVersion = 2)
    {
        var mon = template?.CloneCompound() ?? NewMon(pk, dataVersion);
        var version = mon.GetInt("cobblemon:data_version", dataVersion);

        // Species and form: the template's own ids while they still mean the same Pokémon.
        var oldSpecies = CobblemonTables.Species(mon.GetString("Species") ?? "");
        if (oldSpecies != pk.Species) mon.SetString("Species", CobblemonTables.SpeciesId(pk.Species));
        // The form Cobblemon shows now (by its aspects), before anything here changes it.
        var oldFormId = oldSpecies == 0 ? "normal" : CobblemonFormId(mon, oldSpecies);
        // A form from an older game the games' format could not hold, which Cobblemon has (Rock Star Pikachu).
        var carried = pk.Form == 0 && CarriedForms.Find(pk) is { } kept && kept.Species == pk.Species
            ? CobblemonTables.FormIdNamed(pk.Species, kept.Name) : null;
        if (carried is not null && carried != oldFormId)
        {
            mon.SetString("FormId", carried);
            SetFormAspects(mon, oldSpecies == 0 ? pk.Species : oldSpecies, oldFormId, pk.Species, carried);
        }
        else if (carried is null && (template is null || oldSpecies != pk.Species || FormOf(mon, pk.Species) != pk.Form))
        {
            var formId = CobblemonTables.FormId(pk.Species, pk.Form);
            mon.SetString("FormId", formId);
            SetFormAspects(mon, oldSpecies == 0 ? pk.Species : oldSpecies, oldFormId, pk.Species, formId);
        }
        WriteMiniorColor(mon, pk);
        WriteCosplay(mon, pk);
        WriteGameForm(mon, pk);

        mon.SetInt("Level", pk.CurrentLevel);
        mon.SetInt("Experience", (int)Math.Min(pk.EXP, int.MaxValue));
        mon.SetInt("Friendship", pk.CurrentFriendship);
        mon.SetString("Gender", CobblemonTables.GenderId(pk.Gender));
        mon.SetBool("Shiny", pk.IsShiny);
        if (CobblemonTables.NatureFrom(mon.GetString("Nature")) != pk.Nature || !mon.Has("Nature"))
            mon.SetString("Nature", CobblemonTables.NatureId(pk.Nature));
        if (pk.StatAlignment != pk.Nature) mon.SetString("MintedNature", CobblemonTables.NatureId(pk.StatAlignment));
        else mon.Remove("MintedNature");
        if ((byte)CobblemonTables.BallFrom(mon.GetString("CaughtBall")) != pk.Ball || !mon.Has("CaughtBall"))
            mon.SetString("CaughtBall", CobblemonTables.BallId((Ball)pk.Ball));
        if (pk is ITeraType tera && (CobblemonTables.TeraTypeFrom(mon.GetString("TeraType")) != tera.TeraTypeOriginal || !mon.Has("TeraType")))
            mon.SetString("TeraType", CobblemonTables.TeraTypeId(tera.TeraTypeOriginal));
        if (pk is IAlpha alpha && (alpha.IsAlpha || mon.Has("Alpha"))) mon.SetBool("Alpha", alpha.IsAlpha);

        WriteStats(mon, pk, version);
        WriteMoves(mon, pk);
        WriteAbility(mon, pk);
        WriteHeldItem(mon, pk);
        WriteNickname(mon, pk);
        WriteMarks(mon, pk);
        if (pk is IAppliedMarkings7 markings)
        {
            var values = Enumerable.Range(0, 6).Select(i => (int)markings.GetMarking(i)).ToArray();
            if (values.Any(v => v != 0) || mon.Has("Markings"))
                mon.Set("Markings", new NbtList(NbtType.Int, values.Select(v => (NbtTag)new NbtInt(v))));
        }
        WriteTrainerAndMet(mon, pk);
        return mon;
    }

    private static NbtCompound NewMon(PKM pk, int dataVersion)
    {
        var mon = new NbtCompound();
        mon.SetString("Species", CobblemonTables.SpeciesId(pk.Species));
        mon.SetString("FormId", "normal");
        mon.Set("UUID", new NbtIntArray(UuidFor(pk)));
        mon.SetInt("Level", 1);
        mon.SetInt("Experience", 0);
        mon.SetInt("Friendship", 0);
        mon.SetString("Gender", "GENDERLESS");
        mon.SetBool("Shiny", false);
        mon.SetBool("Tradeable", true);
        mon.SetString("Nature", "cobblemon:hardy");
        mon.SetString("CaughtBall", "cobblemon:poke_ball");
        mon.Set("Ability", new NbtCompound());
        mon.Set("MoveSet", new NbtList(NbtType.Compound));
        mon.Set("BenchedMoves", new NbtList(NbtType.Compound));
        mon.Set("EVs", new NbtCompound());
        mon.Set("IVs", new NbtCompound());
        var clone = pk.Clone();
        clone.ResetPartyStats();
        mon.SetInt("Health", clone.Stat_HPMax);
        mon.SetInt("HealingTimer", -1);
        mon.SetInt("FaintedTimer", -1);
        mon.SetInt("DmaxLevel", 0);
        mon.Set("GmaxFactor", new NbtByte(0));
        mon.SetString("TeraType", "cobblemon:normal");
        mon.SetFloat("ScaleModifier", 1.0f);
        var evolutions = new NbtCompound();
        evolutions.Set("progress", new NbtList(NbtType.End));
        evolutions.Set("pending", new NbtList(NbtType.End));
        mon.Set("Evolutions", evolutions);
        mon.Set("PersistentData", new NbtCompound());
        mon.SetInt("cobblemon:data_version", dataVersion);
        return mon;
    }

    private static void WriteStats(NbtCompound mon, PKM pk, int version)
    {
        int[] iv = [pk.IV_HP, pk.IV_ATK, pk.IV_DEF, pk.IV_SPA, pk.IV_SPD, pk.IV_SPE];
        int[] ev = [pk.EV_HP, pk.EV_ATK, pk.EV_DEF, pk.EV_SPA, pk.EV_SPD, pk.EV_SPE];
        var ht = pk as IHyperTrain;
        bool[] hyper = ht is null ? new bool[6] : [ht.HT_HP, ht.HT_ATK, ht.HT_DEF, ht.HT_SPA, ht.HT_SPD, ht.HT_SPE];

        var ivs = mon.GetCompound("IVs") ?? new NbtCompound();
        var nested = version >= 2 || ivs.Has("Base");
        var baseIvs = nested ? ivs.GetCompound("Base") ?? new NbtCompound() : ivs;
        for (var i = 0; i < 6; i++) baseIvs.SetInt("cobblemon:" + Stats[i], iv[i]);
        if (nested)
        {
            ivs.Set("Base", baseIvs);
            var trained = ivs.GetCompound("HyperTrained") ?? new NbtCompound();
            for (var i = 0; i < 6; i++)
            {
                if (hyper[i]) { if (!trained.Has("cobblemon:" + Stats[i])) trained.SetInt("cobblemon:" + Stats[i], 31); }
                else trained.Remove("cobblemon:" + Stats[i]);
            }
            ivs.Set("HyperTrained", trained);
        }
        mon.Set("IVs", ivs);

        var evs = mon.GetCompound("EVs") ?? new NbtCompound();
        var evTarget = evs.GetCompound("Base") ?? evs;
        for (var i = 0; i < 6; i++) evTarget.SetInt("cobblemon:" + Stats[i], ev[i]);
        mon.Set("EVs", evs);
    }

    private static void WriteMoves(NbtCompound mon, PKM pk)
    {
        var old = mon.GetList("MoveSet")?.Items.OfType<NbtCompound>().ToList() ?? [];
        ushort[] moves = [pk.Move1, pk.Move2, pk.Move3, pk.Move4];
        int[] ups = [pk.Move1_PPUps, pk.Move2_PPUps, pk.Move3_PPUps, pk.Move4_PPUps];
        int[] pp = [pk.Move1_PP, pk.Move2_PP, pk.Move3_PP, pk.Move4_PP];
        var list = new NbtList(NbtType.Compound);
        for (var i = 0; i < 4; i++)
        {
            if (moves[i] == 0 || CobblemonTables.MoveId(moves[i]) is not { } id) continue;
            var entry = old.FirstOrDefault(o => CobblemonTables.Move(o.GetString("MoveName")) == moves[i])?.CloneCompound() ?? new NbtCompound();
            entry.SetString("MoveName", entry.GetString("MoveName") is { } kept && CobblemonTables.Move(kept) == moves[i] ? kept : id);
            entry.SetInt("MovePP", pp[i]);
            entry.SetInt("RaisedPPStages", ups[i]);
            list.Add(entry);
        }
        if (list.Count == 0 && old.Count > 0) return; // nothing the games know: Cobblemon's moves stay
        mon.Set("MoveSet", list);

        // Moves it no longer has go to Cobblemon's bench, as forgetting a move in Cobblemon does.
        var bench = mon.GetList("BenchedMoves") ?? new NbtList(NbtType.Compound);
        foreach (var dropped in old.Where(o => !moves.Contains(CobblemonTables.Move(o.GetString("MoveName")))))
        {
            var name = dropped.GetString("MoveName");
            if (name is null || bench.Items.OfType<NbtCompound>().Any(b => b.GetString("MoveName") == name)) continue;
            var benched = new NbtCompound();
            benched.SetInt("RaisedPPStages", dropped.GetInt("RaisedPPStages"));
            benched.SetString("MoveName", name);
            bench.Add(benched);
        }
        // A benched move it knows again leaves the bench.
        bench.Items.RemoveAll(b => b is NbtCompound c && moves.Contains(CobblemonTables.Move(c.GetString("MoveName"))) && CobblemonTables.Move(c.GetString("MoveName")) != 0);
        mon.Set("BenchedMoves", bench);
    }

    private static void WriteAbility(NbtCompound mon, PKM pk)
    {
        var ability = mon.GetCompound("Ability") ?? new NbtCompound();
        if (CobblemonTables.Ability(ability.GetString("AbilityName")) == pk.Ability && ability.Has("AbilityName"))
        {
            mon.Set("Ability", ability);
            return;
        }
        var fresh = new NbtCompound();
        fresh.SetString("AbilityName", CobblemonTables.AbilityId(pk.Ability) ?? "");
        var index = pk.PersonalInfo.GetIndexOfAbility(pk.Ability);
        if (index < 0) fresh.SetBool("AbilityForced", true);
        else
        {
            // Cobblemon's pool: the two common abilities at the lowest priority, the hidden one above.
            fresh.SetInt("AbilityIndex", index == 2 ? 0 : index);
            fresh.SetString("AbilityPriority", index == 2 ? "LOW" : "LOWEST");
        }
        mon.Set("Ability", fresh);
    }

    private static void WriteHeldItem(NbtCompound mon, PKM pk)
    {
        var held = mon.Get("HeldItem");
        var current = HeldItem(mon);
        if (current == pk.HeldItem) return; // the same item, or a Minecraft item the games had no slot for
        if (pk.HeldItem == 0 || CobblemonTables.ItemId(pk.HeldItem) is not { } id)
        {
            if (current != 0) mon.Remove("HeldItem");
            return;
        }
        var item = held as NbtCompound ?? new NbtCompound();
        item = item.CloneCompound();
        item.Remove("components");
        item.SetString("id", id);
        item.SetInt("count", 1);
        mon.Set("HeldItem", item);
    }

    private static void WriteNickname(NbtCompound mon, PKM pk)
    {
        if (pk.IsNicknamed)
        {
            if (NicknameText(mon.Get("Nickname")) != pk.Nickname) mon.SetString("Nickname", pk.Nickname);
            return;
        }
        // Not nicknamed: a nickname that is only the species' name may stay (Transporter 1 wrote those).
        var kept = NicknameText(mon.Get("Nickname"));
        if (kept is not null && !kept.Equals(SpeciesName.GetSpeciesName(pk.Species, (int)LanguageID.English), StringComparison.OrdinalIgnoreCase))
            mon.Remove("Nickname");
    }

    private static void WriteMarks(NbtCompound mon, PKM pk)
    {
        if (pk is not IRibbonIndex ribbons) return;
        var marks = mon.GetList("Marks") ?? new NbtList(NbtType.String);
        // Cobblemon's own marks (no ribbon in the games) stay; shared ones follow the games.
        var kept = marks.Items.OfType<NbtString>().Where(m => CobblemonTables.Mark(m.Value) < 0).Select(m => m.Value).ToList();
        foreach (var index in CobblemonTables.SharedMarks.Order())
            if (ribbons.GetRibbon(index) && CobblemonTables.MarkId(index) is { } id && !kept.Contains(id)) kept.Add(id);
        if (kept.Count == 0 && !mon.Has("Marks")) return;
        mon.Set("Marks", new NbtList(NbtType.String, kept.Select(k => (NbtTag)new NbtString(k))));
        if (pk is IRibbonSetAffixed affixed)
        {
            var active = mon.GetString("ActiveMark");
            var activeIndex = active is null ? -1 : CobblemonTables.Mark(active);
            if (affixed.AffixedRibbon >= 0 && CobblemonTables.MarkId(affixed.AffixedRibbon) is { } chosen) mon.SetString("ActiveMark", chosen);
            else if (activeIndex >= 0) mon.Remove("ActiveMark");
        }
    }

    private static void WriteTrainerAndMet(NbtCompound mon, PKM pk)
    {
        var pd = mon.GetCompound("PersistentData") ?? new NbtCompound();
        var fromGames = pk.Version != 0;
        var hadRecord = Transporter1Record(pd) is not null;

        if (!mon.Has("PokemonOriginalTrainerType"))
        {
            // A Pokémon from the games: its trainer is a name, which Cobblemon keeps for NPC trainers.
            mon.SetString("PokemonOriginalTrainerType", "NPC");
            mon.SetString("PokemonOriginalTrainer", pk.OriginalTrainerName);
        }

        if (fromGames || hadRecord)
        {
            // Transporter 1's record: what the old Transporter, and this one, read back. A record the
            // Pokémon already had changes only where the games changed it (older Transporter 1 records
            // have fewer fields, and stay that way); a new one is written whole.
            var before = hadRecord ? ToPkm(mon) : null;
            void Put<T>(string key, Func<PKM, T> value, Action<T> write)
            {
                var now = value(pk);
                if (before is null || !EqualityComparer<T>.Default.Equals(now, value(before))) write(now);
            }
            Put("MetLocation", p => p.Version != 0 ? p.MetLocation.ToString(CultureInfo.InvariantCulture) : "", v => pd.SetString("MetLocation", fromGames ? v : pd.GetString("MetLocation") ?? LovelyPlace));
            Put("MetLevel", p => p.MetLevel, v => pd.SetInt("MetLevel", v));
            Put("MetDate", p => p.MetDate, v => pd.SetString("MetDate", DateText(v)));
            Put("TID", p => p.TID16, v => pd.SetLong("TID", v));
            Put("SID", p => p.SID16, v => pd.SetLong("SID", v));
            Put("PID", p => p.PID, v => pd.SetLong("PID", v));
            Put("EncryptionConstant", p => p.EncryptionConstant, v => pd.SetLong("EncryptionConstant", v));
            Put("Language", p => p.Language, v => pd.SetInt("Language", v));
            Put("OriginGame", p => p.Version, v => pd.SetString("OriginGame", v != 0 ? v.ToString() : "Cobblemon"));
            Put("OriginalTrainer", p => p.OriginalTrainerName, v => pd.SetString("OriginalTrainer", v));
            Put("OriginalTrainerGender", p => p.OriginalTrainerGender, v => pd.SetInt("OriginalTrainerGender", v));
            Put("HomeTracker", p => p is IHomeTrack h ? h.Tracker : 0, v => pd.SetLong("HomeTracker", (long)v));
            Put("Height", p => p is IScaledSize z ? z.HeightScalar : 0, v => pd.SetInt("Height", v));
            Put("Weight", p => p is IScaledSize z ? z.WeightScalar : 0, v => pd.SetInt("Weight", v));
            Put("Scale", p => p is IScaledSize3 z ? z.Scale : 0, v => pd.SetInt("Scale", v));
            Put("Ribbons", p => string.Join(',', RibbonsOf(p)), _ =>
            {
                var have = RibbonsOf(pk);
                pd.Set("Ribbons", pd.Get("Ribbons") is NbtList ? new NbtList(NbtType.Int, have.Select(r => (NbtTag)new NbtInt(r))) : new NbtIntArray(have));
            });
            Put("RelearnFlags", p => string.Join(',', FlagsOf(p)), _ =>
            {
                var flags = FlagsOf(pk);
                pd.Set("RelearnFlags", pd.Get("RelearnFlags") is NbtList ? new NbtList(NbtType.Byte, flags.Select(f => (NbtTag)new NbtByte((sbyte)f))) : new NbtByteArray(flags));
            });
            Put("FatefulEncounter", p => p.FatefulEncounter, v => pd.SetBool("FatefulEncounter", v));
            Put("Memories", p => p is IMemoryOT m ? (m.OriginalTrainerMemory, m.OriginalTrainerMemoryIntensity, m.OriginalTrainerMemoryFeeling, m.OriginalTrainerMemoryVariable) : default, v =>
            {
                var memories = pd.GetCompound("Memories") ?? new NbtCompound();
                memories.SetInt("MemoryType", v.Item1);
                memories.SetInt("MemoryIntensity", v.Item2);
                memories.SetInt("MemoryFeeling", v.Item3);
                memories.SetInt("MemoryVariable", v.Item4);
                pd.Set("Memories", memories);
            });
            Put("EggLocation", p => p.EggLocation, v => { if (v != 0 || pd.Has("EggLocation")) pd.SetString("EggLocation", v.ToString(CultureInfo.InvariantCulture)); });
            Put("EggDate", p => p.EggMetDate, v => { if (v is not null || pd.Has("EggDate")) pd.SetString("EggDate", DateText(v)); });
            Put("PokerusStrain", p => p.PokerusStrain, v => pd.SetInt("PokerusStrain", v));
            Put("PokerusDays", p => p.PokerusDays, v => pd.SetInt("PokerusDays", v));
            Put("CurrentHandler", p => p.CurrentHandler, v => pd.SetInt("CurrentHandler", v));
            Put("HandlingTrainerName", p => p.HandlingTrainerName, v => { if (v.Length > 0 || pd.Has("HandlingTrainerName")) pd.SetString("HandlingTrainerName", v); });
            Put("HandlingTrainerGender", p => p.HandlingTrainerGender, v => pd.SetInt("HandlingTrainerGender", v));
            Put("HandlingTrainerFriendship", p => p.HandlingTrainerFriendship, v => pd.SetInt("HandlingTrainerFriendship", v));
            Put("AbilityNumber", p => p.AbilityNumber, v => pd.SetInt("AbilityNumber", v));
            Put("StatNature", p => p.StatAlignment == p.Nature ? -1 : (int)p.StatAlignment, v =>
            {
                if (v >= 0) pd.SetString("StatNature", v.ToString(CultureInfo.InvariantCulture));
                else pd.Remove("StatNature");
            });
            Put("RelearnMove1", p => p.RelearnMove1, v => pd.SetInt("RelearnMove1", v));
            Put("RelearnMove2", p => p.RelearnMove2, v => pd.SetInt("RelearnMove2", v));
            Put("RelearnMove3", p => p.RelearnMove3, v => pd.SetInt("RelearnMove3", v));
            Put("RelearnMove4", p => p.RelearnMove4, v => pd.SetInt("RelearnMove4", v));
        }
        mon.Set("PersistentData", pd);

        // Met data in Cobblemon's own form only for a Cobblemon catch: it needs a real biome, and a
        // Pokémon from the games has none (its met location is in the record above).
        if (!fromGames && CobblemonMetOf(mon) is { } met)
        {
            AddNativeMet(mon, pk.MetLevel);
            // The side mod's copy, for servers that still run it.
            if (!pd.Has("MetLocation") || ushort.TryParse(pd.GetString("MetLocation"), out _) || pd.GetString("MetLocation") == LovelyPlace)
            {
                pd.SetString("MetLocation", met.Biome);
                if (met.Date is { } sideDate) pd.SetString("MetDate", sideDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                pd.SetInt("MetLevel", met.Level > 0 ? met.Level : pk.MetLevel);
                if (!pd.Has("OriginGame")) pd.SetString("OriginGame", "Cobblemon");
            }
        }
    }

    private static int[] RibbonsOf(PKM pk) =>
        pk is IRibbonIndex r ? [.. Enumerable.Range(0, (int)RibbonIndex.MAX_COUNT).Where(r.GetRibbon)] : [];

    private static byte[] FlagsOf(PKM pk) =>
        pk is ITechRecord tr ? [.. Enumerable.Range(0, tr.Permit.RecordCountUsed).Select(i => tr.GetMoveRecordFlag(i) ? (byte)1 : (byte)0)] : [];

    private static readonly string[] MiniorColors = ["red", "orange", "yellow", "green", "blue", "indigo", "violet"];
    private const string GameFormKey = "PKForgeForm";
    private const string GameFormSpeciesKey = "PKForgeFormSpecies";

    /// <summary>
    /// The games' form of a Cobblemon Pokémon: its FormId; for a Meteor Form Minior, the colour of its core
    /// feature; and when Cobblemon could not keep a form the games have (it shows, and saves, the base form
    /// for one it lacks, such as a Pikachu cap or a Scatterbug's pattern), the form PKForge saved beside it.
    /// </summary>
    public static byte FormOf(NbtCompound mon, ushort species)
    {
        var form = ShownForm(mon, species);
        if (form == 0 && mon.GetCompound("PersistentData") is { } pd && pd.GetNumber(GameFormKey) is { } saved and > 0
            && pd.GetNumber(GameFormSpeciesKey) == species && saved < FormConverter.GetFormList(species, GameInfo.GetStrings("en").Types, GameInfo.GetStrings("en").forms, ["", "F", ""], EntityContext.Gen9).Length)
            return (byte)saved;
        return form;
    }

    /// <summary>The games' form for the form Cobblemon shows (a Meteor Minior by its core's colour).</summary>
    private static byte ShownForm(NbtCompound mon, ushort species)
    {
        var formId = CobblemonFormId(mon, species);
        var form = CobblemonTables.Form(species, formId);
        if (species == (ushort)Species.Minior && formId == "meteor")
            return (byte)Math.Max(0, Array.IndexOf(MiniorColors, Feature(mon, "core_color") ?? ""));
        return form;
    }

    /// <summary>
    /// The form Cobblemon shows: chosen, as Cobblemon chooses, by the Pokémon's aspects (its features' and its
    /// forced ones, and its gender's), for Cobblemon saves a Vivillon's pattern or a Minior's shield as a
    /// feature beside a FormId of "normal". Its FormId when no form's aspects match (a form an add-on gives).
    /// </summary>
    public static string CobblemonFormId(NbtCompound mon, ushort species)
    {
        var aspects = new HashSet<string>(StringComparer.Ordinal);
        foreach (var forced in mon.GetList("ForcedAspects")?.Items.OfType<NbtString>() ?? []) aspects.Add(forced.Value);
        foreach (var feature in mon.GetList("Features")?.Items.OfType<NbtCompound>() ?? [])
            if (feature.GetString("cobblemon:feature_id") is { } id && feature.Get(id) is { } value && CobblemonTables.FeatureAspect(id, value) is { } aspect)
                aspects.Add(aspect);
        aspects.Add((mon.GetString("Gender") ?? "").ToLowerInvariant());
        return CobblemonTables.FormIdForAspects(species, aspects) ?? mon.GetString("FormId") ?? "normal";
    }

    /// <summary>A string feature's value ("core_color": "red"), or null.</summary>
    private static string? Feature(NbtCompound mon, string id) =>
        mon.GetList("Features")?.Items.OfType<NbtCompound>().FirstOrDefault(f => f.GetString("cobblemon:feature_id") == id)?.GetString(id)
        ?? mon.GetString(id);

    /// <summary>Minior's colour, as its core_color feature (the form is "meteor" or the colour).</summary>
    private static void WriteMiniorColor(NbtCompound mon, PKM pk)
    {
        if (pk.Species != (ushort)Species.Minior || pk.Form > 13) return;
        var color = MiniorColors[pk.Form % 7];
        if (Feature(mon, "core_color") != color) SetFeature(mon, "core_color", color);
    }

    /// <summary>A cosplay Pikachu (an add-on's form) is shown by its "cosplay" feature: "rock_star" for Rock Star.</summary>
    private static void WriteCosplay(NbtCompound mon, PKM pk)
    {
        if (pk.Species != (ushort)Species.Pikachu) return;
        var formId = mon.GetString("FormId") ?? "normal";
        if (CobblemonTables.OlderForm(pk.Species, formId) is not { Context: EntityContext.Gen6 } cosplay) return;
        var value = new string([.. cosplay.Name.ToLowerInvariant().Replace(' ', '_').Where(c => char.IsLetterOrDigit(c) || c == '_')]);
        if (Feature(mon, "cosplay") != value) SetFeature(mon, "cosplay", value);
    }

    /// <summary>Sets a string feature ("core_color": "blue"), adding it when the Pokémon has none.</summary>
    private static void SetFeature(NbtCompound mon, string id, string value)
    {
        var features = mon.GetList("Features");
        var feature = features?.Items.OfType<NbtCompound>().FirstOrDefault(f => f.GetString("cobblemon:feature_id") == id);
        if (feature is not null)
        {
            feature.SetString(id, value);
            return;
        }
        var added = new NbtCompound();
        added.SetString("cobblemon:feature_id", id);
        added.SetString(id, value);
        var items = features?.Items.ToList() ?? [];
        items.Add(added);
        mon.Set("Features", new NbtList(NbtType.Compound, items));
    }

    /// <summary>A form the games have and Cobblemon does not is saved beside the Pokémon, so it survives
    /// Cobblemon saving the base form in its place; one Cobblemon has needs no such note.</summary>
    private static void WriteGameForm(NbtCompound mon, PKM pk)
    {
        var pd = mon.GetCompound("PersistentData");
        // Needed when what Cobblemon shows is not the form (or Cobblemon would show its base form instead).
        var needed = pk.Form != 0 && (ShownForm(mon, pk.Species) != pk.Form || !CobblemonTables.HasForm(pk.Species, CobblemonFormId(mon, pk.Species)));
        if (!needed)
        {
            pd?.Remove(GameFormKey);
            pd?.Remove(GameFormSpeciesKey);
            return;
        }
        if (pd is null)
        {
            pd = new NbtCompound();
            mon.Set("PersistentData", pd);
        }
        pd.SetInt(GameFormKey, pk.Form);
        pd.SetInt(GameFormSpeciesKey, pk.Species);
    }

    /// <summary>
    /// Cobblemon chooses a form by its aspects, which come from its features (a Vivillon's vivillon_wings, a
    /// Minior's meteor_shield and core_color, a regional flag) or are forced. The new form's aspects are given
    /// through the feature that makes each (forced only when none does); the old form's are taken away: a
    /// flag turned off, a choice set to a value that shows no form (or removed), a forced aspect dropped.
    /// </summary>
    private static void SetFormAspects(NbtCompound mon, ushort oldSpecies, string oldFormId, ushort species, string formId)
    {
        var oldAspects = CobblemonTables.FormAspects(oldSpecies, oldFormId);
        var newAspects = CobblemonTables.FormAspects(species, formId);
        var forced = mon.GetList("ForcedAspects")?.Items.OfType<NbtString>().Select(s => s.Value).ToList() ?? [];
        var features = mon.GetList("Features")?.Items.OfType<NbtCompound>().ToList() ?? [];
        NbtCompound? FeatureNamed(string name) => features.FirstOrDefault(f => f.GetString("cobblemon:feature_id") == name);
        var setByNew = new HashSet<string>(StringComparer.Ordinal);

        foreach (var aspect in newAspects)
        {
            if (CobblemonTables.FeatureGiving(aspect) is not { } giving)
            {
                if (!forced.Contains(aspect)) forced.Add(aspect);
                continue;
            }
            setByNew.Add(giving.Feature);
            var feature = FeatureNamed(giving.Feature);
            if (feature is null)
            {
                feature = new NbtCompound();
                feature.SetString("cobblemon:feature_id", giving.Feature);
                features.Add(feature);
            }
            if (giving.Choice is { } choice) feature.SetString(giving.Feature, choice);
            else feature.Set(giving.Feature, new NbtByte(1));
        }
        foreach (var aspect in oldAspects.Where(a => !newAspects.Contains(a)))
        {
            forced.Remove(aspect);
            if (CobblemonTables.FeatureGiving(aspect) is not { } giving || setByNew.Contains(giving.Feature) || FeatureNamed(giving.Feature) is not { } feature) continue;
            if (giving.Choice is null) feature.Set(giving.Feature, new NbtByte(0));
            else if (CobblemonTables.NeutralChoice(species, giving.Feature) is { } neutral) feature.SetString(giving.Feature, neutral);
            else features.Remove(feature);
        }

        if (forced.Count > 0 || mon.Has("ForcedAspects"))
            mon.Set("ForcedAspects", new NbtList(NbtType.String, forced.Select(a => (NbtTag)new NbtString(a))));
        if (features.Count > 0 || mon.Has("Features"))
            mon.Set("Features", new NbtList(NbtType.Compound, features.Select(f => (NbtTag)f)));
    }

    // ---- Helpers -----------------------------------------------------------------------------

    public static int HeldItem(NbtCompound mon) => mon.Get("HeldItem") switch
    {
        NbtCompound item when item.GetInt("count", 1) > 0 => CobblemonTables.Item(item.GetString("id")),
        NbtString id => CobblemonTables.Item(id.Value),
        _ => 0,
    };

    /// <summary>The Pokémon's UUID as 16 bytes (Minecraft stores it as four ints).</summary>
    public static byte[] UuidBytes(NbtCompound mon)
    {
        var bytes = new byte[16];
        var ints = mon.Get("UUID") switch
        {
            NbtIntArray a => a.Value,
            NbtList l => [.. l.Items.Select(Number)],
            NbtString s when Guid.TryParse(s.Value, out var g) => GuidInts(g),
            _ => [],
        };
        for (var i = 0; i < Math.Min(4, ints.Length); i++)
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(i * 4), ints[i]);
        return bytes;
    }

    /// <summary>The UUID's usual text ("xxxxxxxx-xxxx-…").</summary>
    public static string UuidText(NbtCompound mon)
    {
        var b = UuidBytes(mon);
        var hex = Convert.ToHexString(b).ToLowerInvariant();
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..]}";
    }

    private static int[] GuidInts(Guid guid)
    {
        var hex = guid.ToString("N");
        return [.. Enumerable.Range(0, 4).Select(i => unchecked((int)Convert.ToUInt32(hex.Substring(i * 8, 8), 16)))];
    }

    /// <summary>A stable UUID for a Pokémon that has never been in Cobblemon (version 4 form).</summary>
    public static int[] UuidFor(PKM pk)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"pkforge:{pk.EncryptionConstant:X8}:{pk.PID:X8}:{pk.TID16}:{pk.SID16}:{pk.OriginalTrainerName}"));
        hash[6] = (byte)((hash[6] & 0x0F) | 0x40);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return [.. Enumerable.Range(0, 4).Select(i => System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(i * 4)))];
    }

    private static void MatchShiny(PKM pk, bool shiny)
    {
        if (pk.IsShiny == shiny) return;
        var low = pk.PID & 0xFFFF;
        if (shiny)
        {
            var high = (uint)(pk.TID16 ^ pk.SID16) ^ low;
            pk.PID = (high << 16) | low;
        }
        else pk.PID ^= 0x10000000;
    }

    /// <summary>
    /// The trainer ID and secret ID Transporter 1 gave a Pokémon caught in Cobblemon, as its JsonToPB8
    /// makes them: the first four characters of its trainer's name as UTF-8, two bytes each read as
    /// BitConverter does on Windows ("Mini" → TID 26957, SID 26990). Null when the name is unknown or too short.
    /// </summary>
    public static (ushort Tid, ushort Sid)? TransporterIds(string name, string trainerType = "NPC", CobblemonNames? names = null, string trainer = "")
    {
        // A player whose name could not be found: no name to make the IDs from.
        if (trainerType.Equals("PLAYER", StringComparison.OrdinalIgnoreCase) && names?.Player(trainer) is null) return null;
        name = IdName(name);
        var text = name.Length > 4 ? name[..4] : name;
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length < 2) return null;
        var secret = Math.Min(2, bytes.Length - 2);
        return (BitConverter.ToUInt16(bytes, 0), BitConverter.ToUInt16(bytes, secret));
    }

    /// <summary>
    /// Players who changed their Minecraft name: each of their names → the name their trainer ID is made
    /// from (the old one, so every Pokémon keeps one trainer ID), and the name shown (the new one).
    /// </summary>
    private static readonly Dictionary<string, (string Ids, string Shown)> Renamed = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MiniDuncan"] = ("MiniDuncan", "ArchieDxncan"),
        ["ArchieDxncan"] = ("MiniDuncan", "ArchieDxncan"),
    };

    /// <summary>The name a trainer's IDs are made from: their old name when they changed it.</summary>
    public static string IdName(string name) => Renamed.TryGetValue(name.Trim(), out var r) ? r.Ids : name;

    /// <summary>The name shown for a trainer: their new name when they changed it.</summary>
    public static string ShownName(string name) => Renamed.TryGetValue(name.Trim(), out var r) ? r.Shown : name;

    private static string TrainerName(string trainer, string type, CobblemonNames names)
    {
        var name = type.Equals("PLAYER", StringComparison.OrdinalIgnoreCase)
            ? names.Player(trainer) ?? "Trainer"
            : string.IsNullOrWhiteSpace(trainer) ? "Cobblemon" : trainer;
        return ShownName(name);
    }

    private static string Trim(string text, PKM pk, bool nickname = false)
    {
        var max = nickname ? pk.MaxStringLengthNickname : pk.MaxStringLengthTrainer;
        return text.Length <= max ? text : text[..max];
    }

    private static Nature NatureOf(string value, Nature fallback) =>
        int.TryParse(value, out var n) && n is >= 0 and <= 24 ? (Nature)n : CobblemonTables.NatureFrom(value) is var parsed && Enum.TryParse<Nature>(CobblemonTables.Path(value), true, out _) ? parsed : fallback;

    private static string? NicknameText(NbtTag? tag)
    {
        if (tag is not NbtString s) return null;
        var text = s.Value;
        // A text component written as JSON: {"text":"Name"} or "Name".
        if (text.StartsWith('{') || text.StartsWith('"'))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.String) return doc.RootElement.GetString();
                if (doc.RootElement.TryGetProperty("text", out var t)) return t.GetString();
            }
            catch (System.Text.Json.JsonException) { }
        }
        return text;
    }

    private static int Number(NbtTag tag) => tag switch
    {
        NbtByte b => b.Value,
        NbtShort s => s.Value,
        NbtInt i => i.Value,
        NbtLong l => (int)l.Value,
        NbtString str when int.TryParse(str.Value, out var v) => v,
        _ => 0,
    };

    private static List<int> Numbers(NbtTag tag) => tag switch
    {
        NbtIntArray a => [.. a.Value],
        NbtByteArray b => [.. b.Value.Select(x => (int)x)],
        NbtLongArray l => [.. l.Value.Select(x => (int)x)],
        NbtList list => [.. list.Items.Select(Number)],
        _ => [],
    };

    /// <summary>"2025-2-22" or "2025-02-22"; null when it is not a date.</summary>
    public static DateOnly? ParseDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Trim().Split('-');
        if (parts.Length == 3 && int.TryParse(parts[0], out var y) && int.TryParse(parts[1], out var m) && int.TryParse(parts[2], out var d)
            && y is >= 2000 and <= 2099 && m is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, m))
            return new DateOnly(y, m, d);
        return null;
    }

    private static string DateText(DateOnly? date) =>
        date is { } d ? $"{d.Year}-{d.Month}-{d.Day}" : "";
}

/// <summary>Where a Pokémon was met in Cobblemon: a Minecraft biome, the date and level (all as Cobblemon keeps them).</summary>
public sealed record CobblemonMet(string Biome, DateOnly? Date, int Level, string? Variant)
{
    /// <summary>"minecraft:old_growth_birch_forest" as "Old Growth Birch Forest".</summary>
    public string BiomeName => BiomeNameOf(Biome);

    public static string BiomeNameOf(string biome)
    {
        var path = CobblemonTables.Path(biome).Replace('/', ' ').Replace('_', ' ');
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(path);
    }
}
