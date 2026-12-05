using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using PKHeX.Core;

namespace PKForge.Engine.Cobblemon;

/// <summary>
/// Cobblemon Transporter 1's .json files (one Pokémon each, written by its importer and by PB8ToJson):
/// read as the Cobblemon compound Transporter 1's exporter would have written into the game, so they go
/// through the same converter as a real save. All three ages of the format read; files are written in
/// the newest, with every field JsonToPB8 and Transporter 1 read, so the old app still opens the folder.
/// </summary>
public static class CobblemonLegacyJson
{
    /// <summary>A Pokémon and where Transporter 1 put it in Cobblemon's PC (-1 when it did not say).</summary>
    public sealed record LegacyMon(NbtCompound Mon, int Box, int Slot);

    public static LegacyMon? Read(byte[] file)
    {
        JsonObject? json;
        try { json = JsonNode.Parse(file) as JsonObject; }
        catch (JsonException) { return null; }
        if (json is null || Text(json, "species") is not { Length: > 0 } species) return null;

        var mon = new NbtCompound();
        mon.SetString("Species", "cobblemon:" + CobblemonTables.ShowdownId(CobblemonTables.Path(species)));
        mon.SetString("FormId", Text(json, "form_id") is { Length: > 0 } form ? form : "normal");
        if (json["uuid"] is JsonArray uuid && uuid.Count == 4)
            mon.Set("UUID", new NbtIntArray([.. uuid.Select(u => (int)(Long(u) ?? 0))]));
        else if (Text(json, "uuid") is { } uuidText && Guid.TryParse(uuidText, out var guid))
            mon.SetString("UUID", guid.ToString());
        mon.SetInt("Level", (int)(Long(json["level"]) ?? 1));
        mon.SetInt("Experience", (int)(Long(json["experience"]) ?? 0));
        mon.SetInt("Friendship", (int)(Long(json["friendship"]) ?? 0));
        mon.SetString("Gender", (Text(json, "gender") ?? "GENDERLESS").ToUpperInvariant());
        mon.SetBool("Shiny", Flag(json["shiny"]));
        if (json.ContainsKey("alpha")) mon.SetBool("Alpha", Flag(json["alpha"]));
        if (Text(json, "nickname") is { Length: > 0 } nickname) mon.SetString("Nickname", nickname);
        var ability = new NbtCompound();
        ability.SetString("AbilityName", CobblemonTables.ShowdownId(Text(json, "ability") ?? ""));
        mon.Set("Ability", ability);

        var moves = new NbtList(NbtType.Compound);
        foreach (var move in (json["moves"] as JsonArray)?.Select(m => m?.ToString()) ?? [])
        {
            if (string.IsNullOrWhiteSpace(move)) continue;
            var entry = new NbtCompound();
            entry.SetInt("RaisedPPStages", 0);
            entry.SetString("MoveName", CobblemonTables.ShowdownId(move));
            moves.Add(entry);
        }
        mon.Set("MoveSet", moves);
        mon.Set("BenchedMoves", new NbtList(NbtType.Compound));

        var ivs = new NbtCompound();
        ivs.Set("Base", StatCompound(json["ivs"] as JsonObject));
        ivs.Set("HyperTrained", new NbtCompound());
        mon.Set("IVs", ivs);
        mon.Set("EVs", StatCompound(json["evs"] as JsonObject));
        mon.SetString("Nature", "cobblemon:" + (Text(json, "nature") ?? "hardy").ToLowerInvariant());
        mon.SetString("CaughtBall", Prefixed((Text(json, "caught_ball") ?? "poke_ball").ToLowerInvariant()));
        mon.SetString("TeraType", Prefixed((Text(json, "tera_type") ?? "normal").ToLowerInvariant()));
        if (Long(json["health"]) is { } health) mon.SetInt("Health", (int)health);
        mon.SetInt("HealingTimer", (int)(Long(json["healing_timer"]) ?? -1));
        mon.SetInt("FaintedTimer", -1);
        mon.SetInt("DmaxLevel", (int)(Long(json["gmax_level"]) ?? 0));
        mon.Set("GmaxFactor", new NbtByte(Flag(json["gmax_factor"]) ? (sbyte)1 : (sbyte)0));
        mon.SetFloat("ScaleModifier", (float)(Double(json["scale_modifier"]) ?? 1.0));
        mon.SetBool("Tradeable", true);
        mon.SetString("PokemonOriginalTrainerType", "NPC");
        mon.SetString("PokemonOriginalTrainer", Text(json, "original_trainer") ?? "");

        // Marks: RibbonIndex names ("MarkRare") as Cobblemon's ids.
        var marks = new NbtList(NbtType.String);
        foreach (var name in (json["marks"] as JsonArray)?.Select(m => m?.ToString()) ?? [])
            if (Enum.TryParse<RibbonIndex>(name, out var index) && CobblemonTables.MarkId((int)index) is { } id)
                marks.Add(new NbtString(id));
        if (marks.Count > 0) mon.Set("Marks", marks);

        mon.Set("PersistentData", Record(json));
        mon.SetInt("cobblemon:data_version", 2);
        // Transporter 1 counts boxes and slots from 1 (its file names from 0); unplaced is -1.
        return new LegacyMon(mon, (int)(Long(json["box_number"]) ?? 0) - 1, (int)(Long(json["slot_number"]) ?? 0) - 1);
    }

    /// <summary>The persistent data Transporter 1's exporter wrote: its whole record for a Pokémon from the
    /// games, the met data for a Cobblemon catch.</summary>
    private static NbtCompound Record(JsonObject json)
    {
        var pd = new NbtCompound();
        var met = Text(json, "met_location") ?? CobblemonConverter.LovelyPlace;
        pd.SetString("MetLocation", met);
        pd.SetInt("MetLevel", (int)(Long(json["met_level"]) ?? 0));
        // Transporter 1 dated a catch it knew nothing about with the day it ran: that date means nothing.
        if (!met.Equals(CobblemonConverter.LovelyPlace, StringComparison.OrdinalIgnoreCase) && Text(json, "met_date") is { Length: > 0 } date)
            pd.SetString("MetDate", date);
        pd.SetString("OriginGame", Text(json, "origin_game") ?? "Cobblemon");
        // Whether it left its game as an egg (Transporter 1's is_egg): its link trade is then an egg's.
        if (Flag(json["is_egg"])) pd.SetBool("IsEgg", true);
        if (Long(json["pid"]) is not { } pid || Text(json, "origin_game") is null or "Cobblemon") return pd;

        pd.SetLong("TID", Long(json["tid"]) ?? 0);
        pd.SetLong("SID", Long(json["sid"]) ?? 0);
        pd.SetLong("PID", pid);
        pd.SetLong("EncryptionConstant", Long(json["encryption_constant"]) ?? pid);
        pd.SetInt("Language", (int)(Long(json["language"]) ?? 2));
        pd.SetString("OriginalTrainer", Text(json, "original_trainer") ?? "");
        pd.SetInt("OriginalTrainerGender", (int)(Long(json["original_trainer_gender"]) ?? 0));
        if (Long(json["home_tracker"]) is { } tracker) pd.SetLong("HomeTracker", tracker);
        foreach (var (key, name) in new[] { ("height", "Height"), ("weight", "Weight"), ("scale", "Scale") })
            if (Long(json[key]) is { } value) pd.SetInt(name, (int)value);
        if (json["ribbons"] is JsonArray ribbons)
            pd.Set("Ribbons", new NbtIntArray([.. ribbons.Select(r => (int)(Long(r) ?? -1)).Where(r => r >= 0)]));
        if (json["relearn_flags"] is JsonArray flags && flags.Count > 0)
            pd.Set("RelearnFlags", new NbtByteArray([.. flags.Select(f => Flag(f) ? (byte)1 : (byte)0)]));
        pd.SetBool("FatefulEncounter", Flag(json["fateful_encounter"]));
        if (json["memories"] is JsonObject memories)
        {
            var m = new NbtCompound();
            m.SetInt("MemoryType", (int)(Long(memories["memory_type"]) ?? 0));
            m.SetInt("MemoryIntensity", (int)(Long(memories["memory_intensity"]) ?? 0));
            m.SetInt("MemoryFeeling", (int)(Long(memories["memory_feeling"]) ?? 0));
            m.SetInt("MemoryVariable", (int)(Long(memories["memory_variable"]) ?? 0));
            pd.Set("Memories", m);
        }
        if (Text(json, "egg_location") is { } egg && egg != "0") pd.SetString("EggLocation", egg);
        if (Text(json, "egg_date") is { Length: > 0 } eggDate) pd.SetString("EggDate", eggDate);
        pd.SetInt("PokerusStrain", (int)(Long(json["pokerus_strain"]) ?? 0));
        pd.SetInt("PokerusDays", (int)(Long(json["pokerus_days"]) ?? 0));
        pd.SetInt("CurrentHandler", (int)(Long(json["current_handler"]) ?? 0));
        if (Text(json, "handling_trainer_name") is { Length: > 0 } handler)
        {
            pd.SetString("HandlingTrainerName", handler);
            pd.SetInt("HandlingTrainerGender", (int)(Long(json["handling_trainer_gender"]) ?? 0));
            pd.SetInt("HandlingTrainerFriendship", (int)(Long(json["handling_trainer_friendship"]) ?? 0));
        }
        if (Long(json["ability_number"]) is { } number) pd.SetInt("AbilityNumber", (int)number);
        if (Text(json, "stat_nature") is { Length: > 0 } stat) pd.SetString("StatNature", stat);
        for (var i = 1; i <= 4; i++)
            if (Long(json["relearn_move" + i]) is { } relearn) pd.SetInt("RelearnMove" + i, (int)relearn);
        return pd;
    }

    /// <summary>The Pokémon as a Transporter 1 .json file (the newest form of it).</summary>
    public static byte[] Write(NbtCompound mon, PKM pk, int box, int slot)
    {
        var strings = GameInfo.GetStrings("en");
        var fromGames = pk.Version != 0;
        var met = CobblemonConverter.CobblemonMetOf(mon);
        var ribbons = pk is IRibbonIndex r ? Enumerable.Range(0, (int)RibbonIndex.MAX_COUNT).Where(r.GetRibbon).ToArray() : [];
        var json = new JsonObject
        {
            ["species"] = Slug(strings.specieslist[pk.Species]),
            ["nickname"] = pk.Nickname,
            ["level"] = pk.CurrentLevel,
            ["ability"] = Slug(strings.abilitylist[pk.Ability]),
            ["moves"] = new JsonArray([.. new[] { pk.Move1, pk.Move2, pk.Move3, pk.Move4 }.Where(m => m != 0).Select(m => (JsonNode?)Slug(strings.movelist[m]))]),
            ["ivs"] = Stats(pk.IV_HP, pk.IV_ATK, pk.IV_DEF, pk.IV_SPA, pk.IV_SPD, pk.IV_SPE),
            ["evs"] = Stats(pk.EV_HP, pk.EV_ATK, pk.EV_DEF, pk.EV_SPA, pk.EV_SPD, pk.EV_SPE),
            ["nature"] = pk.Nature.ToString(),
            // A Cobblemon catch: the name Transporter 1 makes its trainer ID from ("MiniDuncan", not "ArchieDxncan").
            ["original_trainer"] = fromGames ? pk.OriginalTrainerName : CobblemonConverter.IdName(pk.OriginalTrainerName),
            ["health"] = mon.GetInt("Health", pk.Stat_HPCurrent),
            ["experience"] = pk.EXP,
            ["shiny"] = pk.IsShiny ? 1 : 0,
            ["alpha"] = mon.GetBool("Alpha") ? 1 : 0,
            ["caught_ball"] = mon.GetString("CaughtBall") ?? CobblemonTables.BallId((Ball)pk.Ball),
            ["gender"] = CobblemonTables.GenderId(pk.Gender),
            ["friendship"] = pk.CurrentFriendship,
            ["healing_timer"] = mon.GetInt("HealingTimer", -1),
            ["gmax_factor"] = mon.GetBool("GmaxFactor") ? 1 : 0,
            ["gmax_level"] = mon.GetInt("DmaxLevel"),
            ["tera_type"] = mon.GetString("TeraType") ?? "cobblemon:normal",
            ["form_id"] = mon.GetString("FormId") ?? "normal",
            ["form"] = pk.Form,
            ["uuid"] = new JsonArray([.. UuidInts(mon).Select(i => (JsonNode?)i)]),
            ["scale_modifier"] = mon.GetDecimal("ScaleModifier") ?? 1.0,
            ["met_date"] = fromGames ? $"{pk.MetDate:yyyy-MM-dd}" : met?.Date is { } d ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "",
            ["met_level"] = pk.MetLevel,
            ["met_location"] = fromGames ? pk.MetLocation.ToString(CultureInfo.InvariantCulture) : met?.Biome ?? CobblemonConverter.LovelyPlace,
            ["origin_game"] = fromGames ? pk.Version.ToString() : "Cobblemon",
            ["language"] = pk.Language,
            ["tid"] = fromGames ? pk.TID16 : null,
            ["pid"] = fromGames ? pk.PID : null,
            ["sid"] = fromGames ? pk.SID16 : null,
            ["home_tracker"] = pk is IHomeTrack home ? home.Tracker : 0,
            ["encryption_constant"] = fromGames ? pk.EncryptionConstant : 0,
            ["height"] = pk is IScaledSize size ? size.HeightScalar : 0,
            ["weight"] = pk is IScaledSize size2 ? size2.WeightScalar : 0,
            ["scale"] = pk is IScaledSize3 scale ? scale.Scale : 0,
            ["ribbons"] = new JsonArray([.. ribbons.Select(i => (JsonNode?)i)]),
            ["marks"] = new JsonArray([.. ribbons.Where(i => CobblemonTables.MarkId(i) is not null).Select(i => (JsonNode?)((RibbonIndex)i).ToString())]),
            ["relearn_flags"] = pk is ITechRecord tr ? new JsonArray([.. Enumerable.Range(0, tr.Permit.RecordCountUsed).Select(i => (JsonNode?)tr.GetMoveRecordFlag(i))]) : new JsonArray(),
            ["fateful_encounter"] = pk.FatefulEncounter,
            ["memories"] = pk is IMemoryOT memory
                ? new JsonObject
                {
                    ["memory_type"] = memory.OriginalTrainerMemory, ["memory_intensity"] = memory.OriginalTrainerMemoryIntensity,
                    ["memory_feeling"] = memory.OriginalTrainerMemoryFeeling, ["memory_variable"] = memory.OriginalTrainerMemoryVariable,
                }
                : new JsonObject { ["memory_type"] = 0, ["memory_intensity"] = 0, ["memory_feeling"] = 0, ["memory_variable"] = 0 },
            ["egg_location"] = pk.EggLocation.ToString(CultureInfo.InvariantCulture),
            ["egg_date"] = pk.EggMetDate is { } egg ? egg.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "",
            ["is_egg"] = pk.IsEgg || mon.GetCompound("PersistentData")?.GetBool("IsEgg") == true,
            ["pokerus_strain"] = pk.PokerusStrain,
            ["pokerus_days"] = pk.PokerusDays,
            ["current_handler"] = pk.CurrentHandler,
            ["handling_trainer_name"] = pk.HandlingTrainerName,
            ["handling_trainer_gender"] = pk.HandlingTrainerGender,
            ["handling_trainer_friendship"] = pk.HandlingTrainerFriendship,
            ["original_trainer_gender"] = pk.OriginalTrainerGender,
            ["ability_number"] = pk.AbilityNumber,
            ["stat_nature"] = pk.StatAlignment != pk.Nature ? ((int)pk.StatAlignment).ToString(CultureInfo.InvariantCulture) : "",
            ["characteristic"] = pk.Characteristic,
            ["tsv"] = pk.ShinyXor >= 0 ? pk.TSV : 0,
            ["psv"] = pk.PSV,
            ["hp_type"] = pk.HPType,
            ["hp_power"] = pk.HPPower,
            ["iv_total"] = pk.IVTotal,
            ["potential_rating"] = pk.PotentialRating,
            ["relearn_move1"] = pk.RelearnMove1,
            ["relearn_move2"] = pk.RelearnMove2,
            ["relearn_move3"] = pk.RelearnMove3,
            ["relearn_move4"] = pk.RelearnMove4,
            ["box_number"] = box + 1,
            ["slot_number"] = slot + 1,
        };
        return JsonSerializer.SerializeToUtf8Bytes(json, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Transporter 1's file name: species, PID, TID, box and slot.</summary>
    public static string FileName(PKM pk, int box, int slot)
    {
        var species = Slug(GameInfo.GetStrings("en").specieslist[pk.Species]);
        return pk.Version != 0 ? $"{species}_{pk.PID}_{pk.TID16}_{box}_{slot}.json" : $"{species}_0_{pk.TID16}_{box}_{slot}.json";
    }

    /// <summary>PokéAPI's name for a species, move or ability ("Mr. Mime" → "mr-mime"), which JsonToPB8 looks up.</summary>
    public static string Slug(string name)
    {
        var text = name.Replace("♀", "-f").Replace("♂", "-m").Normalize(System.Text.NormalizationForm.FormD);
        var chars = new List<char>();
        foreach (var c in text.ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c)) chars.Add(c);
            else if (c is ' ' or '-' && chars.Count > 0 && chars[^1] != '-') chars.Add('-');
        }
        return new string([.. chars]).Trim('-');
    }

    private static JsonObject Stats(int hp, int atk, int def, int spa, int spd, int spe) => new()
    {
        ["hp"] = hp, ["attack"] = atk, ["defence"] = def, ["special_attack"] = spa, ["special_defence"] = spd, ["speed"] = spe,
    };

    private static NbtCompound StatCompound(JsonObject? stats)
    {
        var compound = new NbtCompound();
        foreach (var stat in new[] { "hp", "attack", "defence", "special_attack", "special_defence", "speed" })
            compound.SetInt("cobblemon:" + stat, (int)(Long(stats?[stat]) ?? Long(stats?[stat.Replace("defence", "defense")]) ?? 0));
        return compound;
    }

    private static int[] UuidInts(NbtCompound mon)
    {
        var bytes = CobblemonConverter.UuidBytes(mon);
        return [.. Enumerable.Range(0, 4).Select(i => System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(i * 4)))];
    }

    private static string Prefixed(string id) => id.Contains(':') ? id : "cobblemon:" + id;

    private static string? Text(JsonObject json, string key) => json[key] switch
    {
        null => null,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonNode n => n.ToString(),
    };

    private static long? Long(JsonNode? node) => node switch
    {
        JsonValue v when v.TryGetValue<long>(out var l) => l,
        JsonValue v when v.TryGetValue<ulong>(out var u) => (long)u,
        JsonValue v when v.TryGetValue<double>(out var d) => (long)d,
        JsonValue v when v.TryGetValue<bool>(out var b) => b ? 1 : 0,
        JsonValue v when v.TryGetValue<string>(out var s) && long.TryParse(s, out var p) => p,
        _ => null,
    };

    private static double? Double(JsonNode? node) => node switch
    {
        JsonValue v when v.TryGetValue<double>(out var d) => d,
        JsonValue v when v.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var p) => p,
        _ => null,
    };

    private static bool Flag(JsonNode? node) => Long(node) is { } n && n != 0;
}
