using PKForge.Domain;

namespace PKForge.App.Platforms.Windows;

/// <summary>
/// Windows' own file dialog. A picked file's id is its full path: Windows needs no grant kept
/// for it, so the file stays reachable for as long as it is where it was.
/// </summary>
public sealed class WindowsDocumentPicker : IDocumentPicker
{
    public async ValueTask<PickedDocument?> PickSaveAsync(CancellationToken cancellationToken = default)
    {
        var picked = await MainThread.InvokeOnMainThreadAsync(() => FilePicker.Default.PickAsync()).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return picked is { FullPath: { Length: > 0 } path } ? new PickedDocument(path, picked.FileName) : null;
    }

    public async ValueTask<IReadOnlyList<PickedDocument>> PickManyAsync(CancellationToken cancellationToken = default)
    {
        var picked = await MainThread.InvokeOnMainThreadAsync(() => FilePicker.Default.PickMultipleAsync()).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return [.. (picked ?? []).Where(file => file is { FullPath.Length: > 0 }).Select(file => new PickedDocument(file!.FullPath, file.FileName))];
    }
}

/// <summary>Windows' folder dialog, on PKForge's window. A folder's id is its full path.</summary>
public sealed class WindowsFolderPicker : IFolderPicker
{
    public async ValueTask<PickedFolder?> PickFolderAsync(CancellationToken cancellationToken = default)
    {
        var folder = await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var picker = new global::Windows.Storage.Pickers.FolderPicker
            {
                SuggestedStartLocation = global::Windows.Storage.Pickers.PickerLocationId.ComputerFolder,
                ViewMode = global::Windows.Storage.Pickers.PickerViewMode.List,
            };
            // The picker must be told which window it belongs to (an unpackaged app has no CoreWindow).
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowsWindows.MainHandle());
            return await picker.PickSingleFolderAsync();
        }).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (folder is null || string.IsNullOrEmpty(folder.Path)) return null;
        return new PickedFolder(folder.Path, folder.Name);
    }
}

/// <summary>The native windows behind PKForge's MAUI windows.</summary>
internal static class WindowsWindows
{
    public static Microsoft.UI.Xaml.Window? Main =>
        Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView as Microsoft.UI.Xaml.Window;

    public static IntPtr MainHandle() =>
        Main is { } window ? WinRT.Interop.WindowNative.GetWindowHandle(window)
            : throw new InvalidOperationException("PKForge's window is not open.");
}
