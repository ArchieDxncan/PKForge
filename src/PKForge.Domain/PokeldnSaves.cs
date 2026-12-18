namespace PKForge.Domain;

/// <summary>The FireRed/LeafGreen versions whose Switch save pokeldn backs up and restores.</summary>
public enum SwitchGbaGame { FireRed, LeafGreen }

/// <summary>
/// FireRed/LeafGreen saves on the Switch, through pokeldn's Mystery Gift host (<c>bin/frlg_mg_host.py</c>): the game
/// picks pokeldn under Mystery Gift → Wonder Cards → Friend, and pokeldn copies the console's whole 128 KiB save
/// to a file (<c>--save-backup</c>) or writes a file onto it and makes the game load and save it
/// (<c>--save-restore</c>), over local wireless (pokeldn docs/frlg_gift.md, Save backup and restore). Each game
/// keeps one file in PKForge, which the backup fills and the restore sends.
/// </summary>
public static class PokeldnSaves
{
    /// <summary>The size of a FireRed/LeafGreen save chip.</summary>
    public const int SaveSize = 0x20000;

    /// <summary>The file's name: also how the save reads on Home's shelf.</summary>
    public static string FileName(SwitchGbaGame game) => $"{Name(game)} (Switch).sav";

    public static string Name(SwitchGbaGame game) => game == SwitchGbaGame.FireRed ? "FireRed" : "LeafGreen";

    /// <summary>The game whose file <paramref name="path"/> is, or null for any other file.</summary>
    public static SwitchGbaGame? GameOf(string path)
    {
        var name = Path.GetFileName(path);
        foreach (var game in Enum.GetValues<SwitchGbaGame>())
            if (string.Equals(name, FileName(game), StringComparison.OrdinalIgnoreCase)) return game;
        return null;
    }

    /// <summary>The console steps, as pokeldn's catalog gives them for its Mystery Gift host.</summary>
    public static IReadOnlyList<string> Steps =>
    [
        "Keep the Switch near this PC's Wi-Fi adapter.",
        "On the title screen: Mystery Gift → Wonder Cards → Friend.",
        "Pick POKELDN when it appears, then leave the game alone until PKForge says it's done.",
    ];

    /// <summary>Copies the Switch's save into <paramref name="backup"/>; a backup the link cut short is kept in
    /// <paramref name="partial"/> and the next one goes on from it.</summary>
    public static IReadOnlyList<string> Backup(SwitchGbaGame game, string keys, string backup, string partial) =>
        [.. Common(game, keys), "--save-backup", backup, "--save-resume-dir", partial];

    /// <summary>Writes <paramref name="save"/> onto the Switch; the game loads and saves it.</summary>
    public static IReadOnlyList<string> Restore(SwitchGbaGame game, string keys, string save) =>
        [.. Common(game, keys), "--save-restore", save];

    private static IEnumerable<string> Common(SwitchGbaGame game, string keys)
    {
        if (string.IsNullOrWhiteSpace(keys)) throw new ArgumentException("Local wireless needs the Switch's keys file.", nameof(keys));
        var version = game == SwitchGbaGame.FireRed ? "firered" : "leafgreen";
        return ["--run", "bin/frlg_mg_host.py", "--live", "--version", version, "--expect-console", version, "--keys", keys];
    }

    /// <summary>What pokeldn's exit code means: 0 done, 124 no console came, 130 stopped, else failed.</summary>
    public static string? Failure(int exit) => exit switch
    {
        0 => null,
        124 => "No Switch picked POKELDN in time.",
        130 => "Stopped.",
        _ => "pokeldn couldn't finish.",
    };
}
