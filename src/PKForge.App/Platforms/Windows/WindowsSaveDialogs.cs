using Windows.Storage;
using Windows.Storage.Pickers;

namespace PKForge.App.Platforms.Windows;

/// <summary>Windows' Save dialogs, on PKForge's window, for files PKForge has already written.</summary>
internal static class WindowsSaveDialogs
{
    /// <summary>Copies <paramref name="path"/> to where the player saves it (nothing when cancelled).</summary>
    public static Task SaveCopyAsync(string path, string? title) => MainThread.InvokeOnMainThreadAsync(async () =>
    {
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = Path.GetFileNameWithoutExtension(path),
        };
        var extension = Path.GetExtension(path);
        picker.FileTypeChoices.Add(string.IsNullOrEmpty(extension) ? "File" : $"{extension.TrimStart('.').ToUpperInvariant()} file",
            [string.IsNullOrEmpty(extension) ? "." : extension]);
        if (!string.IsNullOrWhiteSpace(title)) picker.CommitButtonText = "Save";
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowsWindows.MainHandle());
        var target = await picker.PickSaveFileAsync();
        if (target is null) return;
        await Task.Run(() => File.Copy(path, target.Path, overwrite: true));
    });

    /// <summary>Copies every file into a folder the player picks; a name already there gets a free one beside it.</summary>
    public static Task SaveCopiesAsync(IReadOnlyList<string> paths) => MainThread.InvokeOnMainThreadAsync(async () =>
    {
        if (paths.Count == 0) return;
        if (paths.Count == 1) { await SaveCopyAsync(paths[0], null); return; }
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowsWindows.MainHandle());
        StorageFolder? folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;
        await Task.Run(() =>
        {
            var taken = Directory.EnumerateFileSystemEntries(folder.Path).Select(Path.GetFileName).OfType<string>().ToList();
            foreach (var path in paths)
            {
                var name = Domain.SaveInsights.FreeFileName(Path.GetFileName(path), taken);
                taken.Add(name);
                File.Copy(path, Path.Combine(folder.Path, name));
            }
        });
    });
}
