using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PKForge.App.Services;

/// <summary>
/// pokeldn (github.com/Decryptu/pokeldn), a separate program that trades with Switch games over local wireless
/// or, for Sword/Shield, over the game's LAN mode. PKForge downloads its own copy from Settings and runs it as a child process, as
/// pokeldn's app runs its own sessions (<c>pokeldn.exe --run bin/….py</c>), and copies none of its code
/// (it is AGPL-3.0; PKForge is GPL-3.0). Windows only. The copy comes from PKForge's fork (github.com/ArchieDxncan/pokeldn),
/// built by its PKForge release workflow: upstream with the fixes PKForge's live trades need, e.g. a Scarlet/Violet trade
/// whose offer changed.
/// </summary>
public static class Pokeldn
{
    public const string FileName = "pokeldn.exe";
    private const string Repository = "ArchieDxncan/pokeldn";
    private const string LatestUrl = $"https://api.github.com/repos/{Repository}/releases/latest";
    private const string AssetName = "pokeldn-windows-x64.zip";
    private const string VersionFile = "pkforge-version.txt";

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(15),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Whether this platform can run pokeldn at all.</summary>
    public static bool Available => OperatingSystem.IsWindows();

    /// <summary>Where PKForge keeps pokeldn: its own copy, downloaded from Settings. Nothing outside it is used.</summary>
    public static string Folder => Path.Combine(FileSystem.AppDataDirectory, "pokeldn", "app");

    /// <summary>pokeldn's own data folder, shared with its app: its settings, and the <c>ldnd</c> folder that holds
    /// ldnd.exe and the linux-firmware release (pokeldn/app/paths.py: <c>POKELDN_DATA</c>, else
    /// <c>%APPDATA%\pokeldn</c>).</summary>
    public static string DataFolder => Environment.GetEnvironmentVariable("POKELDN_DATA") is { Length: > 0 } data
        ? data
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "pokeldn");

    /// <summary>pokeldn's settings file, where PKForge keeps the keys, radio and adapter choices it shares.</summary>
    public static string SettingsPath => Path.Combine(DataFolder, "settings.json");

    /// <summary>Where ldnd.exe and the unpacked linux-firmware go.</summary>
    public static string LdndFolder => Path.Combine(DataFolder, "ldnd");

    /// <summary>The keys, radio and adapter choices, as pokeldn's settings hold them.</summary>
    public static PKForge.Domain.PokeldnChoices Choices
    {
        get => PKForge.Domain.PokeldnChoices.Read(SettingsPath);
        set => value.Write(SettingsPath);
    }

    /// <summary>The Switch keys file chosen, when it is still there; with none chosen, pokeldn's default place
    /// (<c>%USERPROFILE%\.switch\prod.keys</c>) when a file is there.</summary>
    public static string? Keys
    {
        get
        {
            var chosen = Choices.Keys;
            var path = chosen.Length > 0 ? Environment.ExpandEnvironmentVariables(chosen.StartsWith('~') ? Home + chosen[1..] : chosen)
                : Path.Combine(Home, ".switch", "prod.keys");
            return File.Exists(path) ? path : null;
        }
    }

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>The trades' offers and received Pokémon, a folder per session.</summary>
    /// <summary>pokeldn's Bank folder: the PokeLDN bank's Pokémon, each with pokeldn's .json beside it.</summary>
    public static string BankFolder => PKForge.Domain.PokeldnChoices.BankFolder(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    /// <summary>pokeldn's Received folder, where its own trades leave what came over.</summary>
    public static string ReceivedFolder =>
        PKForge.Domain.PokeldnChoices.ReceivedFolder(SettingsPath, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    public static string TradesFolder => Path.Combine(FileSystem.AppDataDirectory, "pokeldn", "trades");

    /// <summary>The downloaded pokeldn.exe, or null when pokeldn has not been downloaded.</summary>
    public static string? Exe => Available ? ExeIn(Folder) : null;

    /// <summary>The release tag of the downloaded copy ("v0.71.1"), or null when there is none.</summary>
    public static string? InstalledVersion
    {
        get
        {
            if (Exe is null) return null;
            var path = Path.Combine(Folder, VersionFile);
            try { return File.Exists(path) ? File.ReadAllText(path).Trim() : "unknown version"; }
            catch (IOException) { return "unknown version"; }
        }
    }

    private static string? ExeIn(string folder)
    {
        if (!Directory.Exists(folder)) return null;
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true };
        return Directory.EnumerateFiles(folder, FileName, options).FirstOrDefault();
    }

    /// <summary>pokeldn's latest Windows release: its tag, download address, size and SHA-256 (GitHub's digest).</summary>
    public sealed record Release(string Version, string Url, long Bytes, string? Sha256);

    /// <summary>Asks GitHub for pokeldn's latest release.</summary>
    public static async Task<Release> LatestAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestUrl);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        request.Headers.UserAgent.ParseAdd($"PKForge/{AppInfo.Current.VersionString}");
        using var response = await Http.SendAsync(request, timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token).ConfigureAwait(false);

        var root = document.RootElement;
        var version = root.TryGetProperty("tag_name", out var tag) ? tag.GetString() : null;
        if (string.IsNullOrWhiteSpace(version)) throw new InvalidDataException("pokeldn's latest release has no version.");
        var asset = root.TryGetProperty("assets", out var assets)
            ? assets.EnumerateArray().FirstOrDefault(a => a.TryGetProperty("name", out var name) && name.GetString() == AssetName)
            : default;
        if (asset.ValueKind == JsonValueKind.Undefined) throw new InvalidDataException($"pokeldn {version} has no {AssetName}.");
        var url = asset.TryGetProperty("browser_download_url", out var link) ? link.GetString() : null;
        if (string.IsNullOrWhiteSpace(url)) throw new InvalidDataException($"pokeldn {version}'s {AssetName} has no download address.");
        var bytes = asset.TryGetProperty("size", out var size) && size.TryGetInt64(out var n) ? n : 0;
        var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
        var sha256 = digest is not null && digest.StartsWith("sha256:", StringComparison.Ordinal) ? digest["sha256:".Length..] : null;
        return new Release(version, url, bytes, sha256);
    }

    /// <summary>
    /// Downloads <paramref name="release"/>, checks its size and SHA-256 when GitHub gives them, unpacks it beside
    /// the current copy and only then swaps it in: a failed or cancelled download leaves the old copy as it was.
    /// </summary>
    public static async Task InstallAsync(Release release, Action<string, double> onProgress, CancellationToken cancellationToken)
    {
        var parent = Path.GetDirectoryName(Folder)!;
        Directory.CreateDirectory(parent);
        var archive = Path.Combine(parent, AssetName + ".part");
        var staging = Folder + ".new";
        try
        {
            using (var response = await Http.GetAsync(release.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var total = release.Bytes > 0 ? release.Bytes : response.Content.Headers.ContentLength ?? 0;
                await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var target = new FileStream(archive, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
                var buffer = new byte[1 << 16];
                long written = 0, reported = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    written += read;
                    if (written - reported >= 1 << 20)
                    {
                        reported = written;
                        onProgress($"Downloading {written >> 20} / {Math.Max(total, written) >> 20} MB", total > 0 ? 0.9 * written / total : 0);
                    }
                }
                if (release.Bytes > 0 && written != release.Bytes)
                    throw new InvalidDataException($"The download was {written} bytes, not {release.Bytes}.");
            }

            if (release.Sha256 is { } expected)
            {
                onProgress("Checking the download", 0.9);
                await using var check = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
                var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(check, cancellationToken).ConfigureAwait(false));
                if (!string.Equals(hash, expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The download does not match the release's SHA-256.");
            }

            onProgress("Unpacking", 0.92);
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            Unpack(archive, staging, cancellationToken);
            if (ExeIn(staging) is null) throw new InvalidDataException($"The download holds no {FileName}.");
            await File.WriteAllTextAsync(Path.Combine(staging, VersionFile), release.Version, cancellationToken).ConfigureAwait(false);

            if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
            Directory.Move(staging, Folder);
            onProgress("Done", 1);
            AppLog.Info("pokeldn", $"pokeldn {release.Version} installed");
        }
        finally
        {
            TryDelete(archive);
            if (Directory.Exists(staging))
            {
                try { Directory.Delete(staging, recursive: true); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>Writes every entry under <paramref name="folder"/>, refusing any that would land outside it.</summary>
    private static void Unpack(string archive, string folder, CancellationToken cancellationToken)
    {
        var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        using var zip = ZipFile.OpenRead(archive);
        foreach (var entry in zip.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = Path.GetFullPath(Path.Combine(root, entry.FullName));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"The download holds a file outside its folder: {entry.FullName}");
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(target);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    /// <summary>Deletes PKForge's copy of pokeldn. Its trades' files stay.</summary>
    public static void Delete()
    {
        if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Runs <paramref name="exe"/> with <paramref name="args"/> until it ends, handing each output line to
    /// <paramref name="onLine"/> (on a pool thread). Cancelling closes its input, pokeldn's own Stop (it
    /// leaves the session cleanly), and kills it if it has not ended 10 s later. Returns its exit code.
    /// </summary>
    public static async Task<int> RunAsync(string exe, IReadOnlyList<string> args, Action<string> onLine, CancellationToken token,
        string? radio = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        var start = new ProcessStartInfo(exe)
        {
            WorkingDirectory = Path.GetDirectoryName(exe) ?? "",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        // pokeldn/app/runner.py base_env: a managed run stops when its input closes; PKForge sends only
        // legal Pokémon and leaves the HOME tracker empty, as pokeldn does by default.
        start.Environment["PYTHONUNBUFFERED"] = "1";
        start.Environment["POKELDN_MANAGED_RUN"] = "1";
        // PKForge's pokeldn says what happens as JSON lines too (PokeldnTrade.Read); an older one ignores this.
        start.Environment["POKELDN_EVENTS"] = "1";
        start.Environment["POKELDN_HOME_TRACKER"] = "empty";
        start.Environment["POKELDN_ALLOW_ILLEGAL"] = "0";
        // The radio for local wireless (pokeldn/ldn/radios.py): "ldnd:" is the USB Wi-Fi adapter through ldnd's
        // pipe. LAN mode uses none.
        if (radio is not null) start.Environment["POKELDN_RADIO"] = radio;
        foreach (var (name, value) in environment ?? new Dictionary<string, string>()) start.Environment[name] = value;

        using var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        // The pipes are emptied at once: pokeldn blocked on a full pipe stops answering the Switch.
        var pump = new LinePump("pokeldn", onLine);
        process.OutputDataReceived += (_, e) => pump.Add(e.Data);
        process.ErrorDataReceived += (_, e) => pump.Add(e.Data);
        if (!process.Start()) throw new InvalidOperationException("pokeldn did not start.");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using (token.Register(() => Stop(process)))
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        // Every line is handled before the caller reads what the run said.
        pump.Complete();
        await pump.Drained.ConfigureAwait(false);
        return process.ExitCode;
    }

    private static void Stop(Process process)
    {
        try { process.StandardInput.Close(); }
        catch (Exception error) when (error is IOException or InvalidOperationException) { }
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException or System.ComponentModel.Win32Exception) { }
        });
    }
}
