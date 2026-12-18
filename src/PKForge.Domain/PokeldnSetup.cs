using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PKForge.Domain;

/// <summary>
/// The choices pokeldn's own app keeps in its <c>settings.json</c> that PKForge reads and writes, so setup done
/// in either counts for both: the Switch keys file, the radio, and the USB Wi-Fi adapter's ldnd.exe, firmware
/// folder and USB ID (pokeldn's <c>Settings</c>: <c>keys</c>, <c>radio</c>, <c>ldnd_exe</c>, <c>ldnd_firmware</c>,
/// <c>ldnd_usb</c>). Only the path of the keys file is kept, never its contents.
/// </summary>
public sealed record PokeldnChoices(string Keys, string Radio, string LdndExe, string LdndFirmware, string LdndUsb)
{
    /// <summary>pokeldn's radio name for the USB Wi-Fi adapter run through ldnd.</summary>
    public const string AdapterRadio = "ldnd";

    public static readonly PokeldnChoices Empty = new("", "", "", "", "");

    /// <summary>Reads the choices from pokeldn's settings file; <see cref="Empty"/> when it is missing or unreadable.</summary>
    public static PokeldnChoices Read(string path)
    {
        try
        {
            if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path)) is not JsonObject json) return Empty;
            return new(Text(json, "keys"), Text(json, "radio"), Text(json, "ldnd_exe"), Text(json, "ldnd_firmware"), Text(json, "ldnd_usb"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return Empty;
        }
    }

    /// <summary>
    /// pokeldn's Received folder, where its trades leave what came over (pokeldn/app/paths.py): the settings'
    /// <c>received</c> when set (a leading <c>~</c> is <paramref name="home"/>), else <c>Documents/pokeldn/Received</c>
    /// in <paramref name="home"/>, or <c>pokeldn/Received</c> in it when it has no Documents folder.
    /// </summary>
    /// <summary>pokeldn's Bank folder: Documents/pokeldn/Bank (pokeldn/app/paths.py, BANK), or the home folder's
    /// pokeldn/Bank where there is no Documents folder. Unlike Received, pokeldn's settings don't move it.</summary>
    public static string BankFolder(string home)
    {
        var documents = Path.Combine(home, "Documents");
        return Path.Combine(Directory.Exists(documents) ? documents : home, "pokeldn", "Bank");
    }

    public static string ReceivedFolder(string settingsPath, string home)
    {
        try
        {
            if (File.Exists(settingsPath) && JsonNode.Parse(File.ReadAllText(settingsPath)) is JsonObject json
                && Text(json, "received") is { Length: > 0 } chosen)
                return chosen == "~" || chosen.StartsWith("~/", StringComparison.Ordinal) || chosen.StartsWith("~\\", StringComparison.Ordinal)
                    ? Path.Combine(home, chosen.Length > 2 ? chosen[2..] : "")
                    : chosen;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
        }
        var documents = Path.Combine(home, "Documents");
        return Path.Combine(Directory.Exists(documents) ? documents : home, "pokeldn", "Received");
    }

    /// <summary>
    /// Writes the choices into pokeldn's settings file, keeping every other setting in it as it is (a new file
    /// holds only these; pokeldn fills in the rest). Written to a temporary file first, then swapped in.
    /// </summary>
    public void Write(string path)
    {
        JsonObject json;
        try { json = File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject read ? read : []; }
        catch (JsonException) { json = []; }
        json["keys"] = Keys;
        json["radio"] = Radio;
        json["ldnd_exe"] = LdndExe;
        json["ldnd_firmware"] = LdndFirmware;
        json["ldnd_usb"] = LdndUsb;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".pkforge.tmp";
        File.WriteAllText(temporary, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, path, overwrite: true);
    }

    private static string Text(JsonObject json, string key) =>
        json[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
}

/// <summary>
/// How ldnd.exe (unlimitedcoder2's ldnd, which runs a USB Wi-Fi adapter's Linux driver on Windows) is started
/// for pokeldn: <c>ldnd.exe --usb VID:PID --firmware NAME</c>, run in the folder that holds the unpacked
/// linux-firmware release and given that folder's name. ldnd opens the adapter first and only then opens its
/// pipe, so the pipe being there means it is ready (pokeldn docs/hardware_adapters.md).
/// </summary>
public sealed record LdndSetup(string? Exe, string? Firmware, string UsbId)
{
    /// <summary>The program's file name.</summary>
    public const string ExeName = "ldnd.exe";

    /// <summary>The pipe ldnd opens when it is ready, and pokeldn's radio setting that uses it.</summary>
    public const string Pipe = @"\\.\pipe\ldnd";

    /// <summary>How long a just-started ldnd may take to open the adapter (pokeldn waits as long).</summary>
    public static readonly TimeSpan StartWait = TimeSpan.FromSeconds(30);

    /// <summary>Every linux-firmware release has this file at its root.</summary>
    private const string FirmwareMark = "WHENCE";

    private static readonly Regex UsbIdPattern = new("^([0-9A-Fa-f]{4}):([0-9A-Fa-f]{4})$", RegexOptions.CultureInvariant);

    /// <summary>
    /// The setup the choices give, with <paramref name="ldndFolder"/> (the <c>ldnd</c> folder in pokeldn's data
    /// folder) filling in what was not chosen: the ldnd.exe and the newest linux-firmware folder in it.
    /// </summary>
    public static LdndSetup Of(PokeldnChoices choices, string ldndFolder) => new(
        choices.LdndExe.Length > 0 ? choices.LdndExe : FindExe(ldndFolder),
        choices.LdndFirmware.Length > 0 ? FirmwareRoot(choices.LdndFirmware) : FindFirmware(ldndFolder),
        NormalUsbId(choices.LdndUsb));

    /// <summary><c>0bda:b812</c> → <c>0BDA:B812</c>; "" for anything that is not a VID:PID. A Zadig interface
    /// number after it (<c>0BDA:C820:02</c>) is dropped: ldnd takes the device, not one of its interfaces.</summary>
    public static string NormalUsbId(string? text)
    {
        var trimmed = (text ?? "").Trim();
        var parts = trimmed.Split(':');
        if (parts.Length == 3 && parts[2].Length is 1 or 2 && parts[2].All(char.IsAsciiDigit)) trimmed = $"{parts[0]}:{parts[1]}";
        var match = UsbIdPattern.Match(trimmed);
        return match.Success ? $"{match.Groups[1].Value.ToUpperInvariant()}:{match.Groups[2].Value.ToUpperInvariant()}" : "";
    }

    /// <summary>ldnd.exe in <paramref name="folder"/>, or a renamed download of it (<c>ldnd (1).exe</c>); null when none.</summary>
    public static string? FindExe(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return null;
            var exact = Path.Combine(folder, ExeName);
            if (File.Exists(exact)) return exact;
            return Directory.EnumerateFiles(folder, "ldnd*.exe").Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The newest unpacked <c>linux-firmware*</c> folder in <paramref name="folder"/>; null when none.</summary>
    public static string? FindFirmware(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return null;
            var newest = Directory.EnumerateDirectories(folder, "linux-firmware*").OrderDescending(StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            return newest is null ? null : FirmwareRoot(newest);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The folder ldnd wants: an unzip that made <c>linux-firmware-X\linux-firmware-X</c> is looked into once.</summary>
    public static string FirmwareRoot(string path)
    {
        try
        {
            if (File.Exists(Path.Combine(path, FirmwareMark)) || !Directory.Exists(path)) return path;
            var inner = Directory.GetDirectories(path);
            return inner.Length == 1 && File.Exists(Path.Combine(inner[0], FirmwareMark)) ? inner[0] : path;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return path;
        }
    }

    /// <summary>A linux-firmware zip left packed in <paramref name="folder"/>: it has to be unzipped first.</summary>
    public static string? PackedFirmware(string folder)
    {
        try
        {
            return Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "linux-firmware*").FirstOrDefault() : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>What stops ldnd being started, one sentence each; empty when it can be.</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        if (Exe is null) problems.Add("No ldnd.exe: put it in the ldnd folder, or choose it.");
        else if (!File.Exists(Exe)) problems.Add("ldnd.exe is no longer where it was chosen.");
        if (Firmware is null) problems.Add("No linux-firmware folder: unzip a release into the ldnd folder, or choose it.");
        else if (!Directory.Exists(Firmware)) problems.Add("The linux-firmware folder is no longer where it was chosen.");
        else if (!File.Exists(Path.Combine(Firmware, FirmwareMark))) problems.Add("The linux-firmware folder chosen isn't a release: choose the folder with the WHENCE file in it.");
        if (UsbId.Length == 0) problems.Add("No adapter chosen: pick it, or type its USB ID.");
        return problems;
    }

    /// <summary>ldnd's arguments. The firmware goes by its folder's name, from the folder it sits in
    /// (<see cref="WorkingFolder"/>), as ldnd joins it to each firmware file's name.</summary>
    public IReadOnlyList<string> Arguments() => ["--usb", UsbId, "--firmware", Firmware is null ? "" : Path.GetFileName(Firmware.TrimEnd('\\', '/'))];

    /// <summary>The folder ldnd runs in: the one holding the firmware folder.</summary>
    public string? WorkingFolder => Firmware is null ? null : Path.GetDirectoryName(Firmware.TrimEnd('\\', '/'));
}
