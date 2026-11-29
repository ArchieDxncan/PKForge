using System.Diagnostics;
using System.IO.Compression;
using PKForge.App.Services;

namespace PKForge.App.Platforms.Windows;

/// <summary>
/// Updates the portable Windows copy in place. A running exe cannot overwrite itself, so the
/// downloaded release zip is unpacked beside the cache and a small script waits for PKForge to
/// close, copies the new files over the old ones (nothing else in the folder is touched: the
/// player's data lives in the user's app data, never beside the exe), and starts it again.
/// </summary>
public static class WindowsUpdater
{
    private static string InstallDirectory => AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static string ExeName => Path.GetFileName(Environment.ProcessPath ?? "PKForge.App.exe");

    /// <summary>Whether PKForge may write beside its own exe (not so under Program Files without admin).</summary>
    public static bool CanReplaceInstalledFiles()
    {
        try
        {
            var probe = Path.Combine(InstallDirectory, $".pkforge-update-probe-{Environment.ProcessId}");
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Unpacks <paramref name="zipPath"/>, checks it holds PKForge, then hands over to the
    /// update script and closes PKForge. Throws, leaving the installed copy untouched, when the
    /// zip is not a PKForge build.
    /// </summary>
    public static void Stage(string zipPath, string version)
    {
        var staging = Path.Combine(Path.GetDirectoryName(zipPath)!, "staged");
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        ZipFile.ExtractToDirectory(zipPath, staging);

        // A zip made from a folder holds that folder: the build is wherever the exe is.
        var root = Directory.EnumerateFiles(staging, ExeName, SearchOption.AllDirectories)
            .Select(Path.GetDirectoryName)
            .OrderBy(path => path!.Length)
            .FirstOrDefault()
            ?? throw new InvalidDataException($"The downloaded update has no {ExeName}.");

        var script = Path.Combine(Path.GetDirectoryName(zipPath)!, "apply-update.cmd");
        var log = Path.Combine(Path.GetDirectoryName(zipPath)!, "apply-update.log");
        File.WriteAllText(script, string.Join("\r\n",
            "@echo off",
            "setlocal",
            // Wait for this PKForge to close: its files are locked until then.
            ":wait",
            $"tasklist /FI \"PID eq {Environment.ProcessId}\" 2>NUL | find \"{Environment.ProcessId}\" >NUL && (timeout /t 1 /nobreak >NUL & goto wait)",
            // Copy every new file over the old one; robocopy's codes below 8 are successes.
            $"robocopy \"{root}\" \"{InstallDirectory}\" /E /R:5 /W:1 /NP /NFL /NDL > \"{log}\"",
            "if %ERRORLEVEL% GEQ 8 (echo Update to " + version + " failed >> \"" + log + "\")",
            $"start \"\" \"{Path.Combine(InstallDirectory, ExeName)}\"",
            $"rmdir /S /Q \"{staging}\"",
            "endlocal",
            ""));
        AppLog.Info("update", $"Update {version} staged in {root}; closing to apply it");

        Process.Start(new ProcessStartInfo("cmd.exe", $"/C \"{script}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(zipPath)!,
        });
        MainThread.BeginInvokeOnMainThread(() => Application.Current?.Quit());
    }
}
