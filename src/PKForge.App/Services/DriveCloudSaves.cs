using PKForge.Domain;
using PKForge.Engine.Cobblemon;
using PKForge.Infrastructure;
using PKForge.Infrastructure.GoogleDrive;
using PKForge.App.ViewModels;

namespace PKForge.App.Services;

/// <summary>
/// This PC's library for the saves sync: the saves on the shelf and the Cobblemon entries, read and
/// written through the same file access PKForge edits them with. A copy from the cloud goes into a game
/// only after a restore point of what the game had, and never into a save open in PKForge right now.
/// </summary>
public sealed class LibraryCloudSaveHost(IServiceProvider services) : ICloudSaveHost
{
    public IReadOnlyList<CloudSaveCandidate> Saves()
    {
        var shelf = MainThread.InvokeOnMainThreadAsync(() =>
            services.GetService<SavePickerViewModel>()?.Saves.Where(s => !s.IsCopy && !CloudSave.IsCloud(s.DocumentId))
                .Select(s => new CloudSaveCandidate(s.DocumentId, s.GameLabel, s.FileName,
                    // What the other PCs' shelves draw: the art and color follow the game, never the name.
                    new CloudShelfCard(s.GameLabel, s.Identity?.GameLabel ?? s.Guess?.Label, s.ArtLabel, s.Identity?.ColorKey, s.CustomArtKey,
                        s.Generation, s.TrainerName, s.PlayTime, s.LastSavedInGame))).ToList() ?? []).GetAwaiter().GetResult();
        var cobblemon = services.GetService<CobblemonSaveStore>()?.All
            .Select(e => new CloudSaveCandidate(e.DocumentId, CloudSave.CobblemonFolder, $"{e.Name}.cobblemon", new CloudShelfCard(e.Name))) ?? [];
        return [.. shelf, .. cobblemon];
    }

    public async ValueTask<byte[]> ReadAsync(string documentId, CancellationToken cancellationToken) =>
        (await services.GetRequiredService<ISaveFileAccess>().ReadAsync(documentId, cancellationToken).ConfigureAwait(false)).ToArray();

    public async ValueTask<string?> WriteBackAsync(string documentId, byte[] bytes, CancellationToken cancellationToken)
    {
        if (services.GetService<ISaveSessionService>()?.Current?.Document.DocumentId == documentId)
            return "open in PKForge now: the copy from Google Drive goes into the game after you open another save";
        var engine = services.GetRequiredService<ISaveEngine>();
        var access = services.GetRequiredService<ISaveFileAccess>();
        if (CobblemonSaveStore.IsEntry(documentId))
        {
            try { _ = CobblemonPack.Read(bytes); }
            catch (Exception error) when (error is not OperationCanceledException) { return "not a Cobblemon save PKForge can read"; }
        }
        else if (engine.TryDescribe(bytes) is null) return "not a save PKForge can read";

        // A restore point of what the game has now, before anything is written over it.
        var current = await access.ReadAsync(documentId, cancellationToken).ConfigureAwait(false);
        try
        {
            await services.GetRequiredService<IBackupService>().CreateAsync(engine.Open(current), "Before the copy from Google Drive", documentId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            AppLog.Error("google", $"No restore point for {documentId}", error);
            return "no restore point could be made first, so it was not written";
        }
        await access.WriteAtomicallyAsync(documentId, bytes, cancellationToken).ConfigureAwait(false);
        AppLog.Info("google", $"Wrote the copy from Google Drive into {documentId}");
        return null;
    }
}

/// <summary>Drive as a folder tree for the account signed in at the time of each call (the sign-in can
/// change while PKForge runs).</summary>
public sealed class SignedInDriveTree(GoogleDriveService drive) : IFolderTreeAccess
{
    private async Task<GoogleDriveTreeAccess> TreeAsync() =>
        await drive.TreeAsync().ConfigureAwait(false) ?? throw new GoogleAuthException("Not signed in to Google.", signedOut: true);

    public async ValueTask<IReadOnlyList<FolderEntry>> ListTreeAsync(string treeId, CancellationToken cancellationToken = default) =>
        await (await TreeAsync().ConfigureAwait(false)).ListTreeAsync(treeId, cancellationToken).ConfigureAwait(false);

    public async ValueTask<byte[]> ReadAsync(string treeId, string path, CancellationToken cancellationToken = default) =>
        await (await TreeAsync().ConfigureAwait(false)).ReadAsync(treeId, path, cancellationToken).ConfigureAwait(false);

    public async ValueTask WriteAsync(string treeId, string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default) =>
        await (await TreeAsync().ConfigureAwait(false)).WriteAsync(treeId, path, bytes, cancellationToken).ConfigureAwait(false);

    public async ValueTask<bool> DeleteAsync(string treeId, string path, CancellationToken cancellationToken = default) =>
        await (await TreeAsync().ConfigureAwait(false)).DeleteAsync(treeId, path, cancellationToken).ConfigureAwait(false);
}
