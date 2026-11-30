using PKForge.App.Services;
using PKForge.Domain;

namespace PKForge.App.Views;

/// <summary>
/// Settings › Look and feel › Sound effects: on or off, the volume, and the sound pack: the
/// player's own WAV files, copied into the app (they are never shipped with it). Which file plays
/// for what is <see cref="SoundCues"/>; files it does not know are left out.
/// </summary>
public static class SoundEffectsMenu
{
    public static string Summary => SoundEffects.Count == 0
        ? "Sound effects: no sounds yet"
        : $"Sound effects: {(SoundEffects.On ? "ON" : "OFF")} · {SoundEffects.Volume}%";

    public static async Task ShowAsync(Grid host, Action<string> status)
    {
        var start = 0;
        while (true)
        {
            var count = SoundEffects.Count;
            PadOption[] options =
            [
                new($"Sound effects: {(SoundEffects.On ? "ON" : "OFF")}", IconPath: "music", Detail: "Sounds for moving, choosing, picking up and putting down."),
                new($"Volume: {SoundEffects.Volume}%", IconPath: "music", Detail: "How loud the sound effects play."),
                new($"Add sound files ({count})", IconPath: "folder",
                    Detail: "Pick your WAV files (named as in the games, e.g. SEQ_SE_DECIDE4.wav). They are copied into PKForge."),
                new("Play a test sound", IconPath: "play"),
                new(count > 0 ? "Remove the sounds" : "-", IconPath: "delete", Detail: count > 0 ? "Deletes PKForge's copies. Your own files stay where they are." : null),
            ];
            var message = count == 0
                ? "No sounds yet: add your WAV files."
                : $"{count} sound file(s). Each moment plays its own; a file named after a moment (confirm.wav, error.wav…) replaces it.";
            var choice = await PadMenu.ShowAtAsync(host, "Sound effects", message, start, options);
            start = Math.Max(0, Array.FindIndex(options, o => o.Label == choice));
            switch (choice)
            {
                case null:
                    return;
                case var on when on.StartsWith("Sound effects: ", StringComparison.Ordinal):
                    SoundEffects.On = !SoundEffects.On;
                    if (SoundEffects.On) SoundEffects.Play(SoundCue.Confirm);
                    break;
                case var volume when volume.StartsWith("Volume: ", StringComparison.Ordinal):
                {
                    var levels = Enumerable.Range(0, 11).Select(i => i * 10).ToArray();
                    var picked = await PadMenu.ShowAtAsync(host, "Volume", null, Array.IndexOf(levels, SoundEffects.Volume / 10 * 10),
                        [.. levels.Select(l => new PadOption($"{l}%"))]);
                    if (picked is not null && int.TryParse(picked.TrimEnd('%'), out var level))
                    {
                        SoundEffects.Volume = level;
                        SoundEffects.Play(SoundCue.Confirm);
                    }
                    break;
                }
                case var add when add.StartsWith("Add sound files", StringComparison.Ordinal):
                {
                    var services = IPlatformApplication.Current?.Services;
                    if (services?.GetService<IDocumentPicker>() is not { } picker || services.GetService<ISaveFileAccess>() is not { } access) break;
                    var documents = await picker.PickManyAsync();
                    if (documents.Count == 0) break;
                    try
                    {
                        var added = await SoundEffects.ImportAsync(documents, access);
                        status(added == 0
                            ? "None of those are sounds PKForge uses: it looks for the games' names, like SEQ_SE_DECIDE4.wav."
                            : $"Added {added} sound(s){(documents.Count > added ? $"; {documents.Count - added} file(s) left out" : "")}.");
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        status($"The sounds could not be copied. {ErrorText.Plain(error)}");
                    }
                    break;
                }
                case "Play a test sound":
                    SoundEffects.Play(SoundCue.Transfer);
                    break;
                case "Remove the sounds":
                    if (await PadMenu.ConfirmAsync(host, "Remove the sounds?", "PKForge's copies are deleted; your own files are not touched.", "Remove"))
                    {
                        SoundEffects.Clear();
                        status("Sound effects removed.");
                    }
                    break;
            }
        }
    }
}
