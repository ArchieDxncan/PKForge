using PKForge.Domain;

namespace PKForge.App.Platforms.Windows;

/// <summary>
/// Where the Windows builds of the emulators keep their saves when left at their defaults, so
/// Link can offer the folder in one press. Only folders that exist are offered; the picker is
/// always there for the rest (melonDS, for one, saves next to the ROMs, wherever they are).
/// </summary>
internal static class WindowsEmulatorFolders
{
    public static IReadOnlyList<PickedFolder> Suggest(EmulatorKind kind)
    {
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programsX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string[] candidates = kind switch
        {
            // RetroArch's root: the scan prefers its saves folder and skips the rest.
            EmulatorKind.RetroArch =>
            [
                Path.Combine(roaming, "RetroArch"),
                @"C:\RetroArch-Win64",
                @"C:\RetroArch",
                Path.Combine(programs, "RetroArch"),
                Path.Combine(programsX86, "Steam", "steamapps", "common", "RetroArch"),
            ],
            // The user folder holding sdmc, for each Citra-family build.
            EmulatorKind.Azahar =>
            [
                Path.Combine(roaming, "Azahar"),
                Path.Combine(roaming, "Lime3DS"),
                Path.Combine(roaming, "Citra"),
            ],
            // The user folder holding nand, for Eden and the emulators it shares a layout with.
            EmulatorKind.Eden =>
            [
                Path.Combine(roaming, "eden"),
                Path.Combine(roaming, "yuzu"),
                Path.Combine(roaming, "suyu"),
                Path.Combine(roaming, "citron"),
                Path.Combine(roaming, "sudachi"),
            ],
            EmulatorKind.Dolphin =>
            [
                Path.Combine(documents, "Dolphin Emulator", "GC"),
                Path.Combine(roaming, "Dolphin Emulator", "GC"),
            ],
            EmulatorKind.MelonDS => [Path.Combine(roaming, "melonDS")],
            _ => [],
        };
        return [.. candidates
            .Where(path => path.Length > 0 && Directory.Exists(path) && HasContent(kind, path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => new PickedFolder(path, Path.GetFileName(path) is { Length: > 0 } name ? name : path))];
    }

    // Only a folder that holds what the scan looks for: an emulator's settings folder alone is not worth a row.
    private static bool HasContent(EmulatorKind kind, string path) => kind switch
    {
        EmulatorKind.Azahar => Directory.Exists(Path.Combine(path, "sdmc")),
        EmulatorKind.Eden => Directory.Exists(Path.Combine(path, "nand")),
        EmulatorKind.RetroArch => Directory.Exists(Path.Combine(path, "saves")),
        EmulatorKind.MelonDS => Directory.EnumerateFiles(path, "*.sav", SearchOption.TopDirectoryOnly).Any(),
        _ => true,
    };
}
