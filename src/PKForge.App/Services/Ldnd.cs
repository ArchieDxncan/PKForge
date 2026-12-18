using System.Diagnostics;
using System.Text;
using PKForge.Domain;

namespace PKForge.App.Services;

/// <summary>
/// ldnd.exe (unlimitedcoder2's ldnd), which runs a USB Wi-Fi adapter's Linux driver on Windows and lends it to
/// pokeldn over a pipe, so pokeldn can use local wireless without a radio board. PKForge starts it when a session
/// needs it and its pipe isn't open, as pokeldn's app does, keeps it running between sessions and ends it when
/// PKForge closes. An ldnd started some other way is used as it is. Windows only.
/// </summary>
public static class Ldnd
{
    private static readonly object Gate = new();
    private static readonly Queue<string> Lines = new();
    private const int KeptLines = 400;
    private static Process? _process;
    private static bool _exitHooked;

    /// <summary>The setup from pokeldn's settings and its ldnd folder.</summary>
    public static LdndSetup Setup => LdndSetup.Of(Pokeldn.Choices, Pokeldn.LdndFolder);

    /// <summary>Whether ldnd's pipe is open: ldnd is running and has the adapter.</summary>
    public static bool Ready
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            try { return File.Exists(LdndSetup.Pipe); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    /// <summary>What ldnd has printed since PKForge started it, oldest first.</summary>
    public static IReadOnlyList<string> Output
    {
        get { lock (Gate) return [.. Lines]; }
    }

    /// <summary>Whether PKForge's own ldnd is running.</summary>
    public static bool Running
    {
        get
        {
            lock (Gate)
            {
                try { return _process is { HasExited: false }; }
                catch (InvalidOperationException) { return false; }
            }
        }
    }

    /// <summary>
    /// Makes sure ldnd's pipe is open: starts ldnd.exe when it isn't and waits for the pipe, up to
    /// <see cref="LdndSetup.StartWait"/>. Returns null when ready, else why not, in a sentence.
    /// </summary>
    /// <summary>Who sees ldnd's lines as they come: the start screen, only while it waits.</summary>
    private static volatile Action<string>? _watching;

    public static async Task<string?> EnsureReadyAsync(Action<string>? onLine, CancellationToken token)
    {
        _watching = onLine;
        try { return await WaitReadyAsync(token).ConfigureAwait(false); }
        finally { _watching = null; }
    }

    private static async Task<string?> WaitReadyAsync(CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) return "The USB Wi-Fi adapter works on Windows only.";
        if (Ready) return null;
        var setup = Setup;
        if (setup.Problems() is { Count: > 0 } problems) return string.Join(" ", problems);
        if (!Running)
        {
            if (Start(setup) is { } failed) return failed;
        }
        var until = DateTime.UtcNow + LdndSetup.StartWait;
        while (DateTime.UtcNow < until)
        {
            token.ThrowIfCancellationRequested();
            if (Ready) return null;
            if (!Running) return Why("ldnd stopped before it opened the adapter.");
            await Task.Delay(250, token).ConfigureAwait(false);
        }
        return Why($"ldnd didn't open the adapter within {LdndSetup.StartWait.TotalSeconds:0} seconds.");
    }

    /// <summary>The failure with ldnd's last line, which usually says what went wrong.</summary>
    private static string Why(string what)
    {
        var last = Output.LastOrDefault(line => line.Trim().Length > 0);
        return last is null ? what : $"{what} It said: {last.Trim()}";
    }

    private static string? Start(LdndSetup setup)
    {
        lock (Gate)
        {
            Lines.Clear();
            var start = new ProcessStartInfo(setup.Exe!)
            {
                WorkingDirectory = setup.WorkingFolder ?? Pokeldn.LdndFolder,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var arg in setup.Arguments()) start.ArgumentList.Add(arg);
            var process = new Process { StartInfo = start, EnableRaisingEvents = true };
            void Line(string? text)
            {
                if (text is null) return;
                lock (Gate)
                {
                    Lines.Enqueue(text);
                    while (Lines.Count > KeptLines) Lines.Dequeue();
                }
                AppLog.Info("ldnd", text);
                _watching?.Invoke(text);
            }
            // Emptied at once: ldnd blocked on a full pipe stops the radio.
            var pump = new LinePump("ldnd", Line);
            process.OutputDataReceived += (_, e) => pump.Add(e.Data);
            process.ErrorDataReceived += (_, e) => pump.Add(e.Data);
            process.Exited += (_, _) => pump.Complete();
            try
            {
                if (!process.Start())
                {
                    process.Dispose();
                    return "ldnd.exe did not start.";
                }
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                process.Dispose();
                return $"ldnd.exe could not start: {error.Message}";
            }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            _process = process;
            AppLog.Info("ldnd", $"started: {string.Join(' ', setup.Arguments())}");
            if (!_exitHooked)
            {
                _exitHooked = true;
                AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop();
            }
            return null;
        }
    }

    /// <summary>Ends PKForge's own ldnd, if it started one; the adapter is free again.</summary>
    public static void Stop()
    {
        Process? process;
        lock (Gate)
        {
            process = _process;
            _process = null;
        }
        if (process is null) return;
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        finally
        {
            process.Dispose();
        }
    }
}
