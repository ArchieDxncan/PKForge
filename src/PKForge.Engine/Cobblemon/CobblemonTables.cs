using System.Text.Json;
using PKHeX.Core;

namespace PKForge.Engine.Cobblemon;

/// <summary>
/// Cobblemon's ids against PKHeX's, from Cobblemon's own data (Data/cobblemon-ids.json, made by
/// tools/cobblemon-tables/generate.py): species by national number, forms by their Showdown names,
/// moves, abilities and held items by their official numbers, marks and ribbons by RibbonIndex.
/// Natures, balls, tera types and genders are fixed sets, kept here.
/// </summary>
public static class CobblemonTables
{
    private sealed record FormRow(string Name, IReadOnlyList<string> Aspects);

    private sealed record SpeciesRow(int Dex, IReadOnlyDictionary<string, FormRow> Forms);

    /// <summary>A species feature that gives an aspect: a flag (its aspect is its name) or a choice (its format with the choice).</summary>
    private sealed record FeatureRow(bool Flag, string Format, IReadOnlyList<string> Choices);

    private sealed class Table
    {
        public required Dictionary<string, SpeciesRow> Species { get; init; }
        public required Dictionary<int, string> SpeciesByDex { get; init; }
        public required Dictionary<string, FeatureRow> Features { get; init; }
        public required Dictionary<string, int> Moves { get; init; }
        public required Dictionary<int, string> MovesById { get; init; }
        public required Dictionary<string, int> Abilities { get; init; }
        public required Dictionary<int, string> AbilitiesById { get; init; }
        public required Dictionary<string, int> Items { get; init; }
        public required Dictionary<int, string> ItemsById { get; init; }
        public required Dictionary<string, string> ItemPaths { get; init; }
        public required Dictionary<string, int> Marks { get; init; }
        public required Dictionary<int, string> MarksByIndex { get; init; }
    }

    private static readonly Lazy<Table> Data = new(Load);
    private static readonly Lazy<GameStrings> English = new(() => GameInfo.GetStrings("en"));
    private static readonly string[] GenderForms = ["", "F", ""];


    private static Table Load()
    {
        using var stream = typeof(CobblemonTables).Assembly.GetManifestResourceStream("cobblemon.cobblemon-ids.json")
            ?? throw new InvalidOperationException("Cobblemon's id table is missing from the build.");
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;

        var species = new Dictionary<string, SpeciesRow>(StringComparer.Ordinal);
        foreach (var s in root.GetProperty("species").EnumerateObject())
        {
            var forms = s.Value.GetProperty("forms").EnumerateObject().ToDictionary(f => f.Name, f => new FormRow(
                f.Value.GetProperty("name").GetString() ?? "",
                [.. f.Value.GetProperty("aspects").EnumerateArray().Select(a => a.GetString() ?? "").Where(a => a.Length > 0)]), StringComparer.Ordinal);
            species[s.Name] = new SpeciesRow(s.Value.GetProperty("dex").GetInt32(), forms);
        }
        static Dictionary<string, int> Numbers(JsonElement e) =>
            e.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt32(), StringComparer.Ordinal);
        static Dictionary<int, string> Reverse(Dictionary<string, int> map) =>
            map.GroupBy(p => p.Value).ToDictionary(g => g.Key, g => g.OrderBy(p => p.Key.Length).ThenBy(p => p.Key, StringComparer.Ordinal).First().Key);

        var moves = Numbers(root.GetProperty("moves"));
        var abilities = Numbers(root.GetProperty("abilities"));
        var items = Numbers(root.GetProperty("items"));
        var marks = Numbers(root.GetProperty("marks"));
        return new Table
        {
            Species = species,
            Features = root.TryGetProperty("features", out var features)
                ? features.EnumerateObject().ToDictionary(f => f.Name, f => new FeatureRow(
                    f.Value.GetProperty("kind").GetString() == "flag",
                    f.Value.GetProperty("format").GetString() ?? "{{choice}}",
                    [.. f.Value.GetProperty("choices").EnumerateArray().Select(c => c.GetString() ?? "")]), StringComparer.Ordinal)
                : [],
            SpeciesByDex = species.GroupBy(s => s.Value.Dex).ToDictionary(g => g.Key, g => g.OrderBy(s => s.Key.Length).First().Key),
            Moves = moves, MovesById = Reverse(moves),
            Abilities = abilities, AbilitiesById = Reverse(abilities),
            Items = items, ItemsById = Reverse(items),
            ItemPaths = root.GetProperty("itemPaths").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "", StringComparer.Ordinal),
            Marks = marks,
            MarksByIndex = marks.GroupBy(m => m.Value).ToDictionary(g => g.Key, g => g.OrderBy(m => m.Key.Length).First().Key),
        };
    }

    /// <summary>Lower case letters and digits only: how Showdown (and so Cobblemon) writes an id.</summary>
    public static string ShowdownId(string text)
    {
        var normal = text.Replace('♀', 'f').Replace('♂', 'm').Normalize(System.Text.NormalizationForm.FormD);
        return new string([.. normal.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant)]);
    }

    /// <summary>The part after a "namespace:" prefix.</summary>
    public static string Path(string id) => id.IndexOf(':') is var at and >= 0 ? id[(at + 1)..] : id;

    // ---- Species and forms -------------------------------------------------------------------

    public static ushort Species(string cobblemonId)
    {
        var id = Path(cobblemonId);
        if (Data.Value.Species.TryGetValue(id, out var row)) return (ushort)row.Dex;
        // A species Cobblemon has under another id: match PKHeX's English name.
        var names = English.Value.specieslist;
        for (var i = 1; i < names.Length; i++)
            if (ShowdownId(names[i]) == ShowdownId(id)) return (ushort)i;
        return 0;
    }

    public static string SpeciesId(ushort species) =>
        "cobblemon:" + (Data.Value.SpeciesByDex.TryGetValue(species, out var id) ? id : ShowdownId(English.Value.specieslist[species]));

    /// <summary>PKHeX's form for a Cobblemon form id ("alola", "megax", "rockstar"); 0 for the base
    /// form and for forms only Cobblemon has.</summary>
    public static byte Form(ushort species, string? formId)
    {
        if (string.IsNullOrEmpty(formId) || formId == "normal") return 0;
        // Minior's Meteor Form: its colour is a feature beside it (CobblemonConverter reads it); red here.
        if (species == (ushort)PKHeX.Core.Species.Minior && formId == "meteor") return 0;
        return FormIn(species, formId, EntityContext.Gen9) ?? 0;
    }

    /// <summary>
    /// The form <paramref name="formId"/> is in a game generation's own numbering, or null when that
    /// generation has no such form. Matched by name: Cobblemon's Showdown id, its form's name, or one of
    /// the few names the two spell differently (Genesect's drives, Unown's ! and ?, a Super Size pumpkin).
    /// </summary>
    public static byte? FormIn(ushort species, string formId, EntityContext context)
    {
        if (string.IsNullOrEmpty(formId) || formId == "normal") return null;
        var names = Names(species, formId);
        var list = FormList(species, context);
        for (var i = 0; i < list.Length; i++)
        {
            if (list[i].Length == 0) continue;
            var showdown = ShowdownId(ShowdownParsing.GetShowdownFormName(species, list[i]));
            var plain = ShowdownId(list[i]);
            // A Minior's "Red" is its core: the Meteor Form's names start with "M-".
            if (names.Contains(showdown) && !(species == (ushort)PKHeX.Core.Species.Minior && list[i].StartsWith("M-", StringComparison.Ordinal))
                || plain.Length > 0 && names.Contains(plain) || names.Contains(list[i]))
                return (byte)i;
        }
        // Regional and other names Showdown shortens ("Alola", PKHeX "Alolan").
        for (var i = 1; i < list.Length; i++)
        {
            var pk = ShowdownId(list[i]);
            if (pk.Length > 3 && formId.Length > 3 && (pk.StartsWith(formId, StringComparison.Ordinal) || formId.StartsWith(pk, StringComparison.Ordinal)))
                return (byte)i;
        }
        return null;
    }

    /// <summary>A form only older games have (a cosplay Pikachu in Omega Ruby and Alpha Sapphire, a
    /// Spiky-eared Pichu in HeartGold and SoulSilver, an Eternal Floette): the newest generation that has
    /// it, and its name there. Null when Scarlet and Violet's numbering has it, or no game does.</summary>
    public static (EntityContext Context, string Name)? OlderForm(ushort species, string formId)
    {
        if (string.IsNullOrEmpty(formId) || formId == "normal" || FormIn(species, formId, EntityContext.Gen9) is not null) return null;
        foreach (var context in OlderContexts)
            if (FormIn(species, formId, context) is { } form)
                // A Mega, a Primal, Eternamax: battle forms no game keeps in a box.
                return FormInfo.IsBattleOnlyForm(species, form, (byte)context.Generation) || species == (ushort)PKHeX.Core.Species.Eternatus
                    ? null : (context, FormList(species, context)[form]);
        return null;
    }

    /// <summary>Cobblemon's form id for a form known by its name in any game ("Rock Star" → "rockstar").</summary>
    public static string? FormIdNamed(ushort species, string name)
    {
        if (!Data.Value.Species.TryGetValue(Path(SpeciesId(species)), out var row)) return null;
        var id = ShowdownId(name);
        foreach (var (formId, form) in row.Forms)
            if (formId == id || ShowdownId(form.Name) == id || Names(species, formId).Contains(id))
                return formId;
        // A form an add-on gives Cobblemon (the cosplay Pikachu): Showdown's name for it, as those save it.
        return id.Length > 0 ? id : null;
    }

    /// <summary>The form Cobblemon shows for these aspects, as it chooses: the last of the species' forms
    /// whose aspects the Pokémon all has. Null for the base form.</summary>
    public static string? FormIdForAspects(ushort species, IReadOnlySet<string> aspects)
    {
        if (!Data.Value.Species.TryGetValue(Path(SpeciesId(species)), out var row)) return null;
        return row.Forms.LastOrDefault(f => f.Value.Aspects.Count > 0 && f.Value.Aspects.All(aspects.Contains)).Key;
    }

    /// <summary>The aspect a feature's value gives ("vivillon_wings": "meadow" → "vivillon-wings-meadow"); null for none.</summary>
    public static string? FeatureAspect(string feature, NbtTag value) =>
        !Data.Value.Features.TryGetValue(feature, out var row) ? null
        : row.Flag ? value is NbtByte { Value: not 0 } ? feature : null
        : value is NbtString { Value.Length: > 0 } text ? row.Format.Replace("{{choice}}", text.Value, StringComparison.Ordinal) : null;

    /// <summary>The feature, and its value, that gives an aspect ("meteor-form" → meteor_shield = "meteor");
    /// null when no feature gives it (Cobblemon then only shows it as a forced aspect).</summary>
    public static (string Feature, string? Choice)? FeatureGiving(string aspect)
    {
        foreach (var (name, row) in Data.Value.Features)
        {
            if (row.Flag)
            {
                if (name == aspect) return (name, null);
                continue;
            }
            foreach (var choice in row.Choices)
                if (row.Format.Replace("{{choice}}", choice, StringComparison.Ordinal) == aspect) return (name, choice);
        }
        return null;
    }

    /// <summary>A value of a choice feature that shows none of the species' forms ("core" for Minior's
    /// meteor_shield); null when every value does.</summary>
    public static string? NeutralChoice(ushort species, string feature)
    {
        if (!Data.Value.Features.TryGetValue(feature, out var row) || row.Flag) return null;
        var formAspects = Data.Value.Species.TryGetValue(Path(SpeciesId(species)), out var s)
            ? s.Forms.Values.SelectMany(f => f.Aspects).ToHashSet(StringComparer.Ordinal) : [];
        return row.Choices.FirstOrDefault(c => !formAspects.Contains(row.Format.Replace("{{choice}}", c, StringComparison.Ordinal)));
    }

    /// <summary>Whether Cobblemon itself has this form (else it would show, and save, the base form).</summary>
    public static bool HasForm(ushort species, string formId) =>
        formId == "normal" || Data.Value.Species.TryGetValue(Path(SpeciesId(species)), out var row) && row.Forms.ContainsKey(formId);

    /// <summary>Cobblemon's form id for a PKHeX form: "normal" for the base form, or when Cobblemon has no such form.</summary>
    public static string FormId(ushort species, byte form)
    {
        // Minior: the Meteor Form of every colour is Cobblemon's "meteor" (the colour is a feature).
        if (species == (ushort)PKHeX.Core.Species.Minior && form < 7) return "meteor";
        if (Data.Value.Species.TryGetValue(Path(SpeciesId(species)), out var row))
            foreach (var formId in row.Forms.Keys)
                if (FormIn(species, formId, EntityContext.Gen9) == form) return formId;
        if (form == 0) return "normal";
        // A form Cobblemon adds outside the species file, or does not have (cosplay Pikachu, a Pikachu cap):
        // Showdown's name for it, which comes back to the same form.
        var list = FormList(species, EntityContext.Gen9);
        if (form < list.Length && list[form].Length > 0)
        {
            var id = ShowdownId(ShowdownParsing.GetShowdownFormName(species, list[form]));
            if (id.Length > 0 && Form(species, id) == form) return id;
        }
        return "normal";
    }

    private static readonly EntityContext[] OlderContexts = [EntityContext.Gen8, EntityContext.Gen7, EntityContext.Gen6, EntityContext.Gen5, EntityContext.Gen4];

    private static string[] FormList(ushort species, EntityContext context) =>
        FormConverter.GetFormList(species, English.Value.Types, English.Value.forms, GenderForms, context);

    /// <summary>The names a Cobblemon form goes by, as Showdown ids: its own id, its name, and the game's
    /// name for it where the two differ.</summary>
    private static HashSet<string> Names(ushort species, string formId)
    {
        var names = new HashSet<string>(StringComparer.Ordinal) { formId };
        if (Data.Value.Species.TryGetValue(Path(SpeciesId(species)), out var row) && row.Forms.TryGetValue(formId, out var known))
            names.Add(ShowdownId(known.Name));
        if (GameNames.TryGetValue((species, formId), out var game)) names.Add(game);
        return names;
    }

    /// <summary>Forms Cobblemon and the games name differently (as Showdown ids; Unown's as the game writes them).</summary>
    private static readonly Dictionary<(ushort, string), string> GameNames = new()
    {
        [((ushort)PKHeX.Core.Species.Genesect, "douse")] = "water",
        [((ushort)PKHeX.Core.Species.Genesect, "shock")] = "electric",
        [((ushort)PKHeX.Core.Species.Genesect, "burn")] = "fire",
        [((ushort)PKHeX.Core.Species.Genesect, "chill")] = "ice",
        [((ushort)PKHeX.Core.Species.Unown, "exclamation")] = "!",
        [((ushort)PKHeX.Core.Species.Unown, "question")] = "?",
        [((ushort)PKHeX.Core.Species.Pumpkaboo, "super")] = "jumbo",
        [((ushort)PKHeX.Core.Species.Gourgeist, "super")] = "jumbo",
    };

    /// <summary>The aspects that make Cobblemon show a form ("alolan" for Alolan Vulpix); empty for the base form.</summary>
    public static IReadOnlyList<string> FormAspects(ushort species, string formId) =>
        Data.Value.Species.TryGetValue(Path(SpeciesId(species)), out var row) && row.Forms.TryGetValue(formId, out var form) ? form.Aspects : [];

    /// <summary>The aspects ("alolan", "galarian"…) Cobblemon gives a form, as features it keeps on the Pokémon.</summary>
    public static string? RegionalFeature(string formId) => formId switch
    {
        "alola" => "alolan",
        "galar" => "galarian",
        "hisui" => "hisuian",
        "paldea" or "paldeacombat" or "paldeablaze" or "paldeaaqua" => "paldean",
        _ => null,
    };

    // ---- Moves, abilities, items -------------------------------------------------------------

    public static ushort Move(string? showdownId) =>
        showdownId is not null && Data.Value.Moves.TryGetValue(ShowdownId(Path(showdownId)), out var id) && id <= ushort.MaxValue ? (ushort)id : (ushort)0;

    public static string? MoveId(ushort move) => move == 0 ? null
        : Data.Value.MovesById.TryGetValue(move, out var id) ? id : ShowdownId(English.Value.movelist[move]);

    public static int Ability(string? showdownId) =>
        showdownId is not null && Data.Value.Abilities.TryGetValue(ShowdownId(Path(showdownId)), out var id) ? id : 0;

    public static string? AbilityId(int ability) => ability <= 0 ? null
        : Data.Value.AbilitiesById.TryGetValue(ability, out var id) ? id : ShowdownId(English.Value.abilitylist[ability]);

    /// <summary>The games' item for a Minecraft item id ("cobblemon:charcoal_stick", "mega_showdown:gengarite"); 0 when the games have none.</summary>
    public static int Item(string? itemId)
    {
        if (string.IsNullOrEmpty(itemId) || itemId == "minecraft:air") return 0;
        var table = Data.Value;
        if (table.ItemPaths.TryGetValue(itemId, out var renamed) || table.ItemPaths.TryGetValue(Path(itemId), out renamed))
            return table.Items.GetValueOrDefault(renamed);
        if (itemId.StartsWith("minecraft:", StringComparison.Ordinal)) return 0;
        var showdown = ShowdownId(Path(itemId));
        if (table.Items.TryGetValue(showdown, out var id)) return id;
        // Items Showdown leaves out (Exp. Share, evolution items): PKHeX's English names.
        var names = English.Value.itemlist;
        for (var i = 1; i < names.Length; i++)
            if (names[i].Length > 0 && ShowdownId(names[i]) == showdown) return i;
        return 0;
    }

    /// <summary>Cobblemon's item id for a game item; null when Cobblemon has no such item.</summary>
    public static string? ItemId(int item)
    {
        if (item <= 0) return null;
        var table = Data.Value;
        string? showdown = table.ItemsById.TryGetValue(item, out var known) ? known
            : item < English.Value.itemlist.Length && English.Value.itemlist[item].Length > 0 ? ShowdownId(English.Value.itemlist[item]) : null;
        if (showdown is null) return null;
        foreach (var (path, renamed) in table.ItemPaths)
            if (renamed == showdown) return path.Contains(':') ? path : "cobblemon:" + path;
        // Cobblemon's item paths are the English name in snake case.
        var name = item < English.Value.itemlist.Length ? English.Value.itemlist[item] : showdown;
        var snake = new string([.. name.ToLowerInvariant().Replace('é', 'e').Select(c => char.IsAsciiLetterOrDigit(c) ? c : c is ' ' or '-' ? '_' : '\0').Where(c => c != '\0')]);
        var namespaceId = snake.EndsWith("ite", StringComparison.Ordinal) || snake.EndsWith("ite_x", StringComparison.Ordinal) || snake.EndsWith("ite_y", StringComparison.Ordinal)
            ? "mega_showdown:" : "cobblemon:";
        return namespaceId + snake;
    }

    // ---- Natures, balls, types, genders, marks -----------------------------------------------

    public static Nature NatureFrom(string? id) =>
        id is not null && Enum.TryParse<Nature>(Path(id), ignoreCase: true, out var nature) && nature <= PKHeX.Core.Nature.Quirky ? nature : PKHeX.Core.Nature.Hardy;

    public static string NatureId(Nature nature) => "cobblemon:" + nature.ToString().ToLowerInvariant();

    private static readonly (string Id, Ball Ball)[] Balls =
    [
        ("master_ball", Ball.Master), ("ultra_ball", Ball.Ultra), ("great_ball", Ball.Great), ("poke_ball", Ball.Poke),
        ("safari_ball", Ball.Safari), ("net_ball", Ball.Net), ("dive_ball", Ball.Dive), ("nest_ball", Ball.Nest),
        ("repeat_ball", Ball.Repeat), ("timer_ball", Ball.Timer), ("luxury_ball", Ball.Luxury), ("premier_ball", Ball.Premier),
        ("dusk_ball", Ball.Dusk), ("heal_ball", Ball.Heal), ("quick_ball", Ball.Quick), ("cherish_ball", Ball.Cherish),
        ("fast_ball", Ball.Fast), ("level_ball", Ball.Level), ("lure_ball", Ball.Lure), ("heavy_ball", Ball.Heavy),
        ("love_ball", Ball.Love), ("friend_ball", Ball.Friend), ("moon_ball", Ball.Moon), ("sport_ball", Ball.Sport),
        ("dream_ball", Ball.Dream), ("beast_ball", Ball.Beast),
        ("ancient_poke_ball", Ball.LAPoke), ("ancient_great_ball", Ball.LAGreat), ("ancient_ultra_ball", Ball.LAUltra),
        ("ancient_feather_ball", Ball.LAFeather), ("ancient_wing_ball", Ball.LAWing), ("ancient_jet_ball", Ball.LAJet),
        ("ancient_heavy_ball", Ball.LAHeavy), ("ancient_leaden_ball", Ball.LALeaden), ("ancient_gigaton_ball", Ball.LAGigaton),
        ("ancient_origin_ball", Ball.LAOrigin), ("strange_ball", Ball.Strange),
        // Cobblemon's own balls have no ball in the games: the nearest one (the original stays in its NBT).
        ("ancient_citrine_ball", Ball.LAPoke), ("ancient_verdant_ball", Ball.LAPoke), ("ancient_azure_ball", Ball.LAPoke),
        ("ancient_roseate_ball", Ball.LAPoke), ("ancient_slate_ball", Ball.LAPoke), ("ancient_ivory_ball", Ball.LAPoke),
        ("citrine_ball", Ball.Poke), ("verdant_ball", Ball.Poke), ("azure_ball", Ball.Poke), ("roseate_ball", Ball.Poke),
        ("slate_ball", Ball.Poke), ("park_ball", Ball.Sport),
    ];

    public static Ball BallFrom(string? id)
    {
        if (id is null) return PKHeX.Core.Ball.Poke;
        var path = Path(id).ToLowerInvariant();
        foreach (var (name, ball) in Balls)
            if (name == path) return ball;
        return PKHeX.Core.Ball.Poke;
    }

    public static string BallId(Ball ball)
    {
        foreach (var (name, b) in Balls)
            if (b == ball) return "cobblemon:" + name;
        return "cobblemon:poke_ball";
    }

    private static readonly string[] Types =
        ["normal", "fighting", "flying", "poison", "ground", "rock", "bug", "ghost", "steel", "fire", "water", "grass", "electric", "psychic", "ice", "dragon", "dark", "fairy"];

    /// <summary>PKHeX's tera type (MoveType order, 99 for Stellar) for "cobblemon:fire".</summary>
    public static MoveType TeraTypeFrom(string? id)
    {
        var path = id is null ? "" : Path(id).ToLowerInvariant();
        if (path == "stellar") return (MoveType)TeraTypeUtil.Stellar;
        var index = Array.IndexOf(Types, path);
        return index < 0 ? MoveType.Normal : (MoveType)index;
    }

    public static string TeraTypeId(MoveType type) =>
        (byte)type == TeraTypeUtil.Stellar ? "cobblemon:stellar" : (int)type < Types.Length ? "cobblemon:" + Types[(int)type] : "cobblemon:normal";

    public static byte GenderFrom(string? gender) => gender?.ToUpperInvariant() switch
    {
        "MALE" => 0,
        "FEMALE" => 1,
        _ => 2,
    };

    public static string GenderId(byte gender) => gender switch { 0 => "MALE", 1 => "FEMALE", _ => "GENDERLESS" };

    /// <summary>PKHeX's RibbonIndex of a Cobblemon mark or ribbon ("cobblemon:mark_alpha"); -1 when the games have none.</summary>
    public static int Mark(string id)
    {
        var full = id.Contains(':') ? id : "cobblemon:" + id;
        return Data.Value.Marks.TryGetValue(full, out var index) && Enum.IsDefined((RibbonIndex)index) ? index : -1;
    }

    public static string? MarkId(int ribbonIndex) => Data.Value.MarksByIndex.GetValueOrDefault(ribbonIndex);

    /// <summary>Every mark and ribbon PKHeX and Cobblemon share, by RibbonIndex.</summary>
    public static IEnumerable<int> SharedMarks => Data.Value.MarksByIndex.Keys.Where(i => Enum.IsDefined((RibbonIndex)i));

    /// <summary>The games' items Cobblemon has.</summary>
    public static IEnumerable<ushort> KnownItems => Data.Value.ItemsById.Keys.Where(i => i is > 0 and <= ushort.MaxValue).Select(i => (ushort)i);

    /// <summary>Unmapped ids, for the tests that check the table covers a save.</summary>
    internal static bool KnowsSpecies(string id) => Data.Value.Species.ContainsKey(Path(id));
}
