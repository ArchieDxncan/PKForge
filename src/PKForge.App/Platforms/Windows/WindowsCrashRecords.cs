using System.Diagnostics;
using System.Text;

namespace PKForge.App.Platforms.Windows;

/// <summary>
/// What Windows wrote down when PKForge died in a way the app could not report itself: a stack
/// overflow, a crash in native code (drawing, audio, the window), or a hang the player ended.
/// Windows keeps these in its Application log: the .NET runtime's own account of a fatal error,
/// with the stack (1026); the faulting module (Application Error, 1000); and hangs (Application
/// Hang, 1002). At start, any of PKForge's from the last week not yet filed becomes a crash
/// report, so it is in the logs the player shares and the app tells them about it.
/// </summary>
internal static class WindowsCrashRecords
{
    private const int MostAtOnce = 5;

    private const string Query =
        "*[System[(Provider[@Name='.NET Runtime'] and EventID=1026) or (Provider[@Name='Application Error'] and EventID=1000)" +
        " or (Provider[@Name='Application Hang'] and EventID=1002)] and System[TimeCreated[timediff(@SystemTime) <= 604800000]]]";

    /// <summary>Files Windows' records of PKForge's unreported deaths through <paramref name="write"/>
    /// (a title and the record's text). Never throws: this is only ever a help.</summary>
    public static void Collect(string folder, Action<string, string> write)
    {
        try
        {
            var exe = Path.GetFileName(Environment.ProcessPath ?? "PKForge.App.exe");
            var seenFile = Path.Combine(folder, "windows-crashes.seen");
            var seen = new HashSet<string>(File.Exists(seenFile) ? File.ReadAllLines(seenFile) : [], StringComparer.Ordinal);
            var records = Read().Where(r => r.Text.Contains(exe, StringComparison.OrdinalIgnoreCase) && !seen.Contains(r.Key))
                .Take(MostAtOnce).Reverse().ToList();
            if (records.Count == 0) return;
            foreach (var (key, title, text) in records)
            {
                write(title, text);
                seen.Add(key);
            }
            Directory.CreateDirectory(folder);
            File.WriteAllLines(seenFile, seen.TakeLast(200));
        }
        catch (Exception error)
        {
            Services.AppLog.Warn("app", $"Windows' crash records could not be read: {error.Message}");
        }
    }

    /// <summary>The records, newest first: a key to know each again by, a title, and the text.</summary>
    private static List<(string Key, string Title, string Text)> Read()
    {
        var start = new ProcessStartInfo("wevtutil.exe")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var argument in new[] { "qe", "Application", "/rd:true", "/c:40", "/f:text", "/q:" + Query })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("wevtutil did not start.");
        var output = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(15_000))
        {
            try { process.Kill(); }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            return [];
        }
        var records = new List<(string, string, string)>();
        // Each record starts "Event[n]:"; its Date and Source lines say when and who.
        foreach (var block in output.GetAwaiter().GetResult().Split("Event[", StringSplitOptions.RemoveEmptyEntries))
        {
            var text = block[(block.IndexOf(':') + 1)..].Trim();
            if (text.Length == 0) continue;
            var date = Field(text, "Date") ?? "";
            var source = Field(text, "Source") ?? "";
            var id = Field(text, "Event ID") ?? "";
            var title = (source, id) switch
            {
                (_, "1002") => "PKForge stopped responding and was closed (recorded by Windows)",
                (".NET Runtime", _) => "PKForge closed without a report: the .NET runtime's record (Windows)",
                _ => "PKForge closed without a report: the faulting module (Windows)",
            };
            records.Add(($"{source}|{id}|{date}", title, text));
        }
        return records;
    }

    private static string? Field(string text, string name)
    {
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith(name + ":", StringComparison.Ordinal)) return trimmed[(name.Length + 1)..].Trim();
        }
        return null;
    }
}
