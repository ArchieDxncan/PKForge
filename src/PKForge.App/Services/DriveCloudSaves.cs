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
/// <remarks>With <paramref name="cobblemonOnly"/>, just the Cobblemon worlds (the PKForge folder carries those); <paramref name="from"/>
/// names where copies come from, for restore points and messages.</remarks>
public sealed class LibraryCloudSaveHost(IServiceProvider services, string from = "Google Drive", bool cobblemonOnly = false) : ICloudSaveHost
{
    public IReadOnlyList<CloudSaveCandidate> Saves()
    {
        if (cobblemonOnly)
        {
            // Worlds with Minecraft files first: a name they share with a kept copy is theirs.
            var worlds = services.GetService<CobblemonSaveStore>()?.All ?? [];
            return [.. worlds.OrderBy(e => e.CopyPath is null ? 0 : 1).Select(e => new CloudSaveCandidate(e.DocumentId, CloudSave.CobblemonFolder, $"{e.Name}.cobblemon"))];
        }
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

    public async ValueTask<byte[]> ReadAsync(string documentId, CancellationToken cancellationToken)
    {
        var now = (await services.GetRequiredService<ISaveFileAccess>().ReadAsync(documentId, cancellationToken).ConfigureAwait(false)).ToArray();
        if (!CobblemonSaveStore.IsEntry(documentId)) return now;
        // A world is packed with what this PC knows around it (players' names, the boxes shown): the same world
        // can pack a little differently each time, and differently on each PC. While its Minecraft files are
        // unchanged it is the copy last agreed with the folder, byte for byte, so nothing goes back and forth.
        if (Agreed(documentId) is { } agreed && CobblemonPack.SameWorld(agreed, now)) return agreed;
        Agree(documentId, now);
        return now;
    }

    /// <summary>The copy of a Cobblemon world last agreed with the folder (or Drive), or null.</summary>
    private static byte[]? Agreed(string documentId)
    {
        try { return File.Exists(AgreedPath(documentId)) ? File.ReadAllBytes(AgreedPath(documentId)) : null; }
        catch (IOException) { return null; }
    }

    private static void Agree(string documentId, byte[] bytes)
    {
        try { AtomicFile.Write(AgreedPath(documentId), bytes); }
        catch (IOException error) { AppLog.Warn("sync", $"The agreed copy of {documentId} was not kept ({error.Message})"); }
    }

    private static string AgreedPath(string documentId) =>
        Path.Combine(FileSystem.AppDataDirectory, "cobblemon", "agreed", PkFileExport.SafeFileName(documentId[CobblemonSaveStore.Prefix.Length..]) + ".cobblemon");

    public async ValueTask<bool> TakeIfSameAsync(string documentId, byte[] theirs, CancellationToken cancellationToken)
    {
        if (!CobblemonSaveStore.IsEntry(documentId) || !CobblemonPack.SameWorld(await ReadAsync(documentId, cancellationToken).ConfigureAwait(false), theirs)) return false;
        Agree(documentId, theirs);
        return true;
    }

    public async ValueTask<string?> WriteBackAsync(string documentId, byte[] bytes, CancellationToken cancellationToken)
    {
        if (services.GetService<ISaveSessionService>()?.Current?.Document.DocumentId == documentId)
            return $"open in PKForge now: the copy from {from} goes into the game after you open another save";
        var engine = services.GetRequiredService<ISaveEngine>();
        var access = services.GetRequiredService<ISaveFileAccess>();
        if (CobblemonSaveStore.IsEntry(documentId))
        {
            try { _ = CobblemonPack.Read(bytes); }
            catch (Exception error) when (error is not OperationCanceledException) { return "not a Cobblemon save PKForge can read"; }
            // The same world as Minecraft has now: nothing to write, and no restore point.
            if (await TakeIfSameAsync(documentId, bytes, cancellationToken).ConfigureAwait(false)) return null;
        }
        else if (engine.TryDescribe(bytes) is null) return "not a save PKForge can read";

        // A restore point of what the game has now, before anything is written over it.
        var current = await access.ReadAsync(documentId, cancellationToken).ConfigureAwait(false);
        try
        {
            await services.GetRequiredService<IBackupService>().CreateAsync(engine.Open(current), $"Before the copy from {from}", documentId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            AppLog.Error("google", $"No restore point for {documentId}", error);
            return "no restore point could be made first, so it was not written";
        }
        await access.WriteAtomicallyAsync(documentId, bytes, cancellationToken).ConfigureAwait(false);
        if (CobblemonSaveStore.IsEntry(documentId)) Agree(documentId, bytes);
        AppLog.Info("sync", $"Wrote the copy from {from} into {documentId}");
        return null;
    }

    /// <summary>
    /// A Cobblemon world that came in through the folder and is no world here (another PC's): kept as
    /// PKForge's own copy and added to the Cobblemon menu under its name. Null when added, else why not.
    /// </summary>
    public ValueTask<string?> AdoptCobblemonAsync(string path, byte[] bytes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fileName = path[(path.LastIndexOf('/') + 1)..];
        if (!fileName.EndsWith(".cobblemon", StringComparison.OrdinalIgnoreCase)) return ValueTask.FromResult<string?>("not a Cobblemon world (.cobblemon)");
        CobblemonPack pack;
        try { pack = CobblemonPack.Read(bytes); }
        catch (Exception error) when (error is not OperationCanceledException) { return ValueTask.FromResult<string?>("not a Cobblemon world PKForge can read"); }
        if (services.GetService<CobblemonSaveStore>() is not { } store) return ValueTask.FromResult<string?>("Cobblemon is not available here");
        var copy = Path.Combine(FileSystem.AppDataDirectory, "cobblemon", "copies", Guid.NewGuid().ToString("N") + ".cobblemon");
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        AtomicFile.Write(copy, bytes);
        var name = Path.GetFileNameWithoutExtension(fileName);
        store.AddCopy(name, pack.Kind, copy, pack.Boxes);
        AppLog.Info("sync", $"{name} came in from {from}: added to the Cobblemon menu");
        return ValueTask.FromResult<string?>(null);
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
