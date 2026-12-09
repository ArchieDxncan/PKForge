using System.Text.Json;
using PKHeX.Core;

namespace PKForge.Engine;

/// <summary>A form a Pokémon has in some game that the format it is in now cannot hold: its name there.</summary>
public sealed record CarriedForm(ushort Species, string Name);

/// <summary>
/// Forms carried across formats that cannot hold them. A form's number means different things in
/// different generations (Pikachu's 1 is Rock Star in Omega Ruby and Alpha Sapphire, Original Cap from
/// Sun and Moon on), so a transfer matches forms by name: a form the target has goes there under its
/// own number; a form it has not becomes the base form, and is remembered here by the Pokémon's
/// encryption constant and PID, to come back when the Pokémon reaches a game (or Cobblemon) that has it.
/// </summary>
public static class CarriedForms
{
    private static readonly Lazy<GameStrings> English = new(() => GameInfo.GetStrings("en"));
    private static readonly string[] GenderForms = ["", "F", ""];

    /// <summary>Where the forms are kept: in memory until the app sets a file at start.</summary>
    public static ICarriedFormStore Store { get; set; } = new InMemoryCarriedForms();

    public static CarriedForm? Find(PKM pk) => pk.EncryptionConstant == 0 && pk.PID == 0 ? null : Store.Find(Key(pk));

    public static void Keep(PKM pk, CarriedForm form)
    {
        if (pk.EncryptionConstant != 0 || pk.PID != 0) Store.Keep(Key(pk), form);
    }

    internal static string Key(PKM pk) => $"{pk.EncryptionConstant:X8}{pk.PID:X8}";

    /// <summary>A form's name in a format ("Rock Star"), or null for none.</summary>
    public static string? Name(ushort species, byte form, EntityContext context)
    {
        var list = FormConverter.GetFormList(species, English.Value.Types, English.Value.forms, GenderForms, context);
        return form < list.Length && list.Length > 1 && list[form].Length > 0 ? list[form] : null;
    }

    /// <summary>The number a format gives the form called <paramref name="name"/>, or null when it has none.</summary>
    public static byte? Number(ushort species, string name, EntityContext context)
    {
        var list = FormConverter.GetFormList(species, English.Value.Types, English.Value.forms, GenderForms, context);
        for (var i = 0; i < list.Length; i++)
            if (list[i].Length > 0 && string.Equals(list[i], name, StringComparison.OrdinalIgnoreCase)) return (byte)i;
        return null;
    }

    /// <summary>
    /// Fixes the form of <paramref name="arrived"/>, just converted from <paramref name="source"/>: the same
    /// form by name, or the base form with the real one remembered, or a remembered form this format has.
    /// Gen 3 and older forms are left as they are (Unown's comes from its PID there). Returns true when
    /// the form changed.
    /// </summary>
    /// <param name="game">The receiving game's species data: a form its format names but the game does not
    /// have (Alolan Vulpix in Brilliant Diamond) is carried like one the format has no name for.</param>
    public static bool Fit(PKM source, PKM arrived, IPersonalTable? game = null)
    {
        if (arrived.Species != source.Species || source.Format < 4 || arrived.Format < 4) return false;
        var before = arrived.Form;
        var name = Name(source.Species, source.Form, source.Context);
        bool Has(byte form) => game is null || game.IsPresentInGame(arrived.Species, form);
        if (source.Form != 0 && name is not null)
        {
            if (Number(arrived.Species, name, arrived.Context) is { } same && Has(same)) arrived.Form = same;
            else
            {
                // No such form here: the base form, and the real one kept for later.
                Keep(source, new CarriedForm(source.Species, name));
                arrived.Form = 0;
            }
        }
        else if (source.Form == 0 && Find(source) is { } carried && carried.Species == arrived.Species
                 && Number(arrived.Species, carried.Name, arrived.Context) is { } back && Has(back))
        {
            arrived.Form = back;
        }
        if (arrived.Form == before) return false;
        arrived.ResetPartyStats();
        arrived.RefreshChecksum();
        return true;
    }
}

public interface ICarriedFormStore
{
    CarriedForm? Find(string key);

    void Keep(string key, CarriedForm form);
}

public sealed class InMemoryCarriedForms : ICarriedFormStore
{
    private readonly Dictionary<string, CarriedForm> _forms = [];
    private readonly Lock _gate = new();

    public CarriedForm? Find(string key)
    {
        lock (_gate) return _forms.GetValueOrDefault(key);
    }

    public void Keep(string key, CarriedForm form)
    {
        lock (_gate) _forms[key] = form;
    }
}

/// <summary>The carried forms in one small json file.</summary>
public sealed class FileCarriedForms(string path) : ICarriedFormStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly Lock _gate = new();
    private Dictionary<string, CarriedForm>? _forms;

    public CarriedForm? Find(string key)
    {
        lock (_gate) return Load().GetValueOrDefault(key);
    }

    public void Keep(string key, CarriedForm form)
    {
        lock (_gate)
        {
            var forms = Load();
            if (forms.TryGetValue(key, out var known) && known == form) return;
            forms[key] = form;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                var temp = path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(forms, Json));
                File.Move(temp, path, overwrite: true);
            }
            catch (IOException) { /* kept in memory for this run */ }
        }
    }

    /// <summary>The file as it is on disk, or null when there is none yet.</summary>
    public byte[]? ReadBytes()
    {
        lock (_gate)
        {
            try { return File.Exists(path) ? File.ReadAllBytes(path) : null; }
            catch (IOException) { return null; }
        }
    }

    /// <summary>True when <paramref name="bytes"/> is a carried forms file.</summary>
    public static bool IsCarriedForms(byte[] bytes) => Parse(bytes) is not null;

    /// <summary>
    /// Takes in another device's copy: its forms, plus any only this device has. When it already has
    /// all of this device's, it is kept byte for byte, so two devices settle on one file.
    /// </summary>
    public void MergeIn(byte[] theirs)
    {
        var incoming = Parse(theirs) ?? throw new InvalidDataException("Not a carried forms file.");
        lock (_gate)
        {
            var extra = Load().Where(pair => !incoming.ContainsKey(pair.Key)).ToList();
            foreach (var (key, form) in extra) incoming[key] = form;
            _forms = incoming;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var temp = path + ".tmp";
            if (extra.Count == 0) File.WriteAllBytes(temp, theirs);
            else File.WriteAllText(temp, JsonSerializer.Serialize(incoming, Json));
            File.Move(temp, path, overwrite: true);
        }
    }

    private static Dictionary<string, CarriedForm>? Parse(byte[] bytes)
    {
        try
        {
            var forms = JsonSerializer.Deserialize<Dictionary<string, CarriedForm>>(bytes, Json);
            return forms is not null && forms.Values.All(form => form is { Name: not null }) ? forms : null;
        }
        catch (JsonException) { return null; }
    }

    private Dictionary<string, CarriedForm> Load()
    {
        if (_forms is not null) return _forms;
        try
        {
            _forms = File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, CarriedForm>>(File.ReadAllText(path), Json) ?? [] : [];
        }
        catch (Exception error) when (error is JsonException or IOException)
        {
            _forms = [];
        }
        return _forms;
    }
}
