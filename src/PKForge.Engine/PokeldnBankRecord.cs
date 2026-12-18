using System.Security.Cryptography;
using System.Text.Json.Nodes;
using PKHeX.Core;

namespace PKForge.Engine;

/// <summary>
/// pokeldn's Bank (its Documents/pokeldn/Bank folder) as a file layout: each Pokémon is a record in one of its seven
/// games' formats, named <c>Species-yyyyMMdd-HHmmss-xxxxxxxx.ext</c>, with a <c>.json</c> beside it that pokeldn's Bank
/// page reads (game, species, summary, legality, a HOME tracker, when, where from, the record's SHA-256). A record
/// without its <c>.json</c> is not in the bank. Interface facts only: the layout is pokeldn's (docs/gui.md, The bank).
/// </summary>
public static class PokeldnBankRecord
{
    /// <summary>pokeldn's game key for each record extension the bank keeps (a .pk3 is FireRed/LeafGreen's).</summary>
    public static readonly IReadOnlyDictionary<string, string> GameOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["pk3"] = "frlg", ["pb7"] = "lgpe", ["pk8"] = "swsh", ["pb8"] = "bdsp", ["pa8"] = "pla", ["pk9"] = "sv", ["pa9"] = "za",
    };

    /// <summary>Whether the bank keeps records of <paramref name="format"/> ("PK8") as they are.</summary>
    public static bool Keeps(string? format) => format is { Length: 3 } && GameOf.ContainsKey(format);

    /// <summary>The record's file name in the bank, without folder: after its species, the time, and 8 random hex digits.</summary>
    public static string FileName(string species, string format, DateTime now)
    {
        var name = new string(species.Where(char.IsAsciiLetterOrDigit).ToArray());
        return $"{(name.Length > 0 ? name : "pokemon")}-{now:yyyyMMdd-HHmmss}-{RandomNumberGenerator.GetInt32(int.MinValue, int.MaxValue):x8}.{format.ToLowerInvariant()}";
    }

    /// <summary>The <c>.json</c> pokeldn keeps beside a record, or null when PKHeX can't read it.</summary>
    /// <param name="legal">PKHeX's verdict on it (the app's legality service gives it).</param>
    /// <param name="origin">Where it came from: a file path, or a word.</param>
    public static JsonObject? Meta(byte[] data, string format, bool legal, string origin, DateTimeOffset created)
    {
        if (!GameOf.TryGetValue(format, out var game) || EntityBytes.Parse(data, format) is not { Species: > 0 } pk) return null;
        var strings = GameInfo.GetStrings("en");
        var species = strings.Species[pk.Species];
        // HOME's tracker when the record has one; otherwise a random one, as pokeldn gives (63 bits, as a string).
        var tracker = pk is IHomeTrack { Tracker: > 0 } home ? home.Tracker : RandomTracker();
        return new JsonObject
        {
            ["game"] = game,
            ["species"] = species,
            ["species_id"] = (int)pk.Species,
            ["shiny"] = pk.IsShiny,
            ["summary"] = Summary(pk, strings),
            ["legal"] = legal,
            ["tracker"] = tracker.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["created"] = created.ToUnixTimeMilliseconds() / 1000.0,
            ["home_tracker"] = "",
            ["origin"] = origin,
            ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(data)),
        };
    }

    /// <summary>The record's SHA-256 as the bank keeps it (lower-case hex): one record is banked once.</summary>
    public static string Digest(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    /// <summary>pokeldn's one-line summary: species (with its form), level, shiny, alpha, nickname, nature, ability, ball, item.</summary>
    public static string Summary(PKM pk, GameStrings strings)
    {
        var species = strings.Species[pk.Species];
        var parts = new List<string>();
        if (pk.Form > 0)
        {
            var forms = FormConverter.GetFormList(pk.Species, strings.types, strings.forms, GameInfo.GenderSymbolASCII, pk.Context);
            parts.Add(pk.Form < forms.Length && forms[pk.Form].Length > 0 ? $"{species}-{forms[pk.Form]}" : species);
        }
        else parts.Add(species);
        parts.Add($"level {pk.CurrentLevel}");
        if (pk.IsShiny) parts.Add("shiny");
        if (pk is IAlpha { IsAlpha: true }) parts.Add("alpha");
        if (pk.IsNicknamed && pk.Nickname.Length > 0) parts.Add($"'{pk.Nickname}'");
        parts.Add(Name(strings.natures, (int)pk.Nature));
        parts.Add(Name(strings.abilitylist, pk.Ability));
        parts.Add(Name(strings.balllist, pk.Ball));
        if (pk.HeldItem > 0 && Name(strings.GetItemStrings(pk.Context), pk.HeldItem) is { Length: > 0 } item) parts.Add($"holding {item}");
        return string.Join(" · ", parts.Where(p => p.Length > 0));
    }

    /// <summary>A random tracker, 1 to 2^63 - 1.</summary>
    private static ulong RandomTracker()
    {
        Span<byte> bytes = stackalloc byte[8];
        RandomNumberGenerator.Fill(bytes);
        return Math.Max(1, BitConverter.ToUInt64(bytes) >> 1);
    }

    private static string Name(IReadOnlyList<string> list, int index) => (uint)index < (uint)list.Count ? list[index] : "";
}
