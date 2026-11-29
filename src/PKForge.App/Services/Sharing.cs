namespace PKForge.App.Services;

/// <summary>
/// Hands a file PKForge made (an export, the logs, a photo) to the player. Android opens its
/// share sheet; on Windows that sheet cannot save to a folder, so the file is saved where the
/// player chooses in Windows' own Save dialog (several files: into a chosen folder). A cancelled
/// dialog is not an error.
/// </summary>
public static class Sharing
{
    public static Task RequestAsync(ShareFileRequest request)
    {
#if WINDOWS
        return request.File is { FullPath: { Length: > 0 } path }
            ? Platforms.Windows.WindowsSaveDialogs.SaveCopyAsync(path, request.Title)
            : Task.CompletedTask;
#else
        return Share.Default.RequestAsync(request);
#endif
    }

    public static Task RequestAsync(ShareMultipleFilesRequest request)
    {
#if WINDOWS
        return Platforms.Windows.WindowsSaveDialogs.SaveCopiesAsync(
            [.. (request.Files ?? []).Select(file => file.FullPath).Where(path => !string.IsNullOrEmpty(path))]);
#else
        return Share.Default.RequestAsync(request);
#endif
    }
}
