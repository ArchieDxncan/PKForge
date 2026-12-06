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
            var worlds = services.GetService<CobblemonSaveStore>()?.Openable() ?? [];
            return [.. worlds.OrderBy(e => e.CopyPath is null ? 0 : 1).Select(e => new CloudSaveCandidate(e.DocumentId, CloudSave.CobblemonFolder, CobblemonSaveStore.SyncName(e)))];
        }
        var shelf = MainThread.InvokeOnMainThreadAsync(() =>
            services.GetService<SavePickerViewModel>()?.Saves.Where(s => !s.IsCopy && !CloudSave.IsCloud(s.DocumentId))
                .Select(s => new CloudSaveCandidate(s.DocumentId, s.GameLabel, s.FileName,
                    // What the other PCs' shelves draw: the art and color follow the game, never the name.
                    new CloudShelfCard(s.GameLabel, s.Identity?.GameLabel ?? s.Guess?.Label, s.ArtLabel, s.Identity?.ColorKey, s.CustomArtKey,
                        s.Generation, s.TrainerName, s.PlayTime, s.LastSavedInGame))).ToList() ?? []).GetAwaiter().GetResult();
        var cobblemon = services.GetService<CobblemonSaveStore>()?.Openable()
            .Select(e => new CloudSaveCandidate(e.DocumentId, CloudSave.CobblemonFolder, $"{SyncName(e)}.cobblemon", new CloudShelfCard(SyncName(e)))) ?? [];
        return [.. shelf, .. cobblemon];
    }

    /// <summary>A Cobblemon entry's name in the folder: a world's player is "World · Player".</summary>
    private static string SyncName(CobblemonEntry entry) => CobblemonSaveStore.PlayerOf(entry.Id) is { } uuid
        ? $"{entry.Name} · {CobblemonWorld.Label(uuid, CobblemonFileAccess.NamesBeside(entry.PartyPath, entry.PcPath))}"
        : entry.Name;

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
        var sessions = services.GetService<ISaveSessionService>();
        var open = sessions?.Current?.Document is { } document && document.DocumentId == documentId ? document : null;
        // A Cobblemon world open in PKForge takes the new copy at once and reopens with it (PKForge writes every
        // edit as it is made, so the open copy holds nothing unsaved). A game save waits until it is closed.
        if (open is not null && !cobblemonOnly)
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
        if (open is not null && sessions is not null)
            return await MainThread.InvokeOnMainThreadAsync(() => TakeIntoOpenWorldAsync(sessions, open, documentId, bytes, cancellationToken)).ConfigureAwait(false);
        await access.WriteAtomicallyAsync(documentId, bytes, cancellationToken).ConfigureAwait(false);
        if (CobblemonSaveStore.IsEntry(documentId)) Agree(documentId, bytes);
        AppLog.Info("sync", $"Wrote the copy from {from} into {documentId}");
        return null;
    }

    /// <summary>
    /// The new copy into the world open in PKForge, on the UI thread so no edit lands between: the open copy is
    /// dropped first (nothing in it can be written over the new one), the new copy written, and the world opened
    /// again from it, so the boxes show it at once.
    /// </summary>
    private async Task<string?> TakeIntoOpenWorldAsync(ISaveSessionService sessions, PickedDocument open, string documentId, byte[] bytes, CancellationToken cancellationToken)
    {
        sessions.Close();
        try
        {
            await services.GetRequiredService<ISaveFileAccess>().WriteAtomicallyAsync(documentId, bytes, cancellationToken);
            Agree(documentId, bytes);
            AppLog.Info("sync", $"Wrote the copy from {from} into {documentId}, open in PKForge: reopened");
        }
        finally
        {
            try
            {
                await sessions.OpenAsync(open, CancellationToken.None);
                services.GetService<BoxBrowserViewModel>()?.RefreshFromCurrentSession();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                AppLog.Error("sync", $"{open.DisplayName} could not be opened again after the copy from {from}", error);
            }
        }
        services.GetService<SavePickerViewModel>()?.Notice($"{open.DisplayName} changed on another PC: the new copy is in.");
        return null;
    }

    /// <summary>
    /// A Cobblemon world that came in through the folder and is no world here (another PC's): kept as
    /// PKForge's own copy and added to the Cobblemon menu under its name. A world's player
    /// ("&lt;world&gt;/&lt;uuid&gt;.cobblemon") joins the copy of that world. Null when added, else why not.
    /// </summary>
    public ValueTask<string?> AdoptCobblemonAsync(string path, byte[] bytes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var relative = path.StartsWith(PkforgeFolder.CobblemonWorldsFolder, StringComparison.OrdinalIgnoreCase)
            ? path[PkforgeFolder.CobblemonWorldsFolder.Length..]
            : path[(path.LastIndexOf('/') + 1)..];
        if (!relative.EndsWith(".cobblemon", StringComparison.OrdinalIgnoreCase)) return ValueTask.FromResult<string?>("not a Cobblemon world (.cobblemon)");
        if (services.GetService<CobblemonSaveStore>() is not { } store) return ValueTask.FromResult<string?>("Cobblemon is not available here");
        if (store.WasRemoved(relative)) return ValueTask.FromResult<string?>("taken off this PC's Cobblemon list");
        var parts = relative.Split('/');
        if (parts.Length > 2) return ValueTask.FromResult<string?>("not where PKForge keeps Cobblemon worlds");
        var uuid = parts.Length == 2 ? Path.GetFileNameWithoutExtension(parts[1]) : null;
        if (uuid is not null && !Guid.TryParse(uuid, out _)) return ValueTask.FromResult<string?>("not one of a world's players (a conflict copy, or a file put there by hand)");
        CobblemonPack pack;
        try { pack = CobblemonPack.Read(bytes); }
        catch (Exception error) when (error is not OperationCanceledException) { return ValueTask.FromResult<string?>("not a Cobblemon world PKForge can read"); }
        var copies = Path.Combine(FileSystem.AppDataDirectory, "cobblemon", "copies");
        if (uuid is not null)
        {
            var world = store.WorldCopy(parts[0], copies);
            var file = CobblemonSaveStore.CopiedPlayerFile(world.CopyPath!, uuid);
            Directory.CreateDirectory(world.CopyPath!);
            AtomicFile.Write(file, bytes);
            AppLog.Info("sync", $"A player of {parts[0]} came in from {from}: added to that world in the Cobblemon menu");
            return ValueTask.FromResult<string?>(null);
        }
        var copy = Path.Combine(copies, Guid.NewGuid().ToString("N") + ".cobblemon");
        Directory.CreateDirectory(copies);
        AtomicFile.Write(copy, bytes);
        var name = Path.GetFileNameWithoutExtension(relative);
        store.AddCopy(name, pack.Kind, copy, pack.Boxes);
        AppLog.Info("sync", $"{name} came in from {from}: added to the Cobblemon menu");
        return ValueTask.FromResult<string?>(null);
    }

    /// <summary>
    /// A Cobblemon world removed from the folder by another PC: a copy kept here only for the folder goes too
    /// (a world's copy once its last player has). A world with Minecraft files here, or one open now, stays and goes up again.
    /// </summary>
    public ValueTask<bool> DropCobblemonAsync(string documentId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (services.GetService<CobblemonSaveStore>() is not { } store || store.Get(documentId) is not { CopyPath: { } copy } entry) return ValueTask.FromResult(false);
        if (services.GetService<ISaveSessionService>()?.Current?.Document.DocumentId == documentId) return ValueTask.FromResult(false);
        try { File.Delete(copy); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return ValueTask.FromResult(false); }
        var id = documentId[CobblemonSaveStore.Prefix.Length..];
        if (CobblemonSaveStore.PlayerOf(id) is null) store.Drop(id);
        else if (store.Get(id[..id.IndexOf(CobblemonSaveStore.PlayerSeparator)]) is { } world && store.PlayersOf(world).Count == 0) store.Drop(world.Id);
        AppLog.Info("sync", $"{entry.Name} was removed from {from}: taken off the Cobblemon menu here");
        return ValueTask.FromResult(true);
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
