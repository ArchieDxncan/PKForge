using PKForge.Domain;
using PKForge.Engine.Cobblemon;

namespace PKForge.App.Services;

/// <summary>
/// Cobblemon worlds live in Minecraft's folders, which the PKForge folder's watcher does not see: when PKForge
/// writes one, the folder is asked to sync, as it is after any other data write.
/// </summary>
public sealed class CobblemonWorldWrites(ISaveFileAccess inner, IServiceProvider services) : ISaveFileAccess
{
    public ValueTask<ReadOnlyMemory<byte>> ReadAsync(string documentId, CancellationToken cancellationToken = default) =>
        inner.ReadAsync(documentId, cancellationToken);

    public async ValueTask WriteAtomicallyAsync(string documentId, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
    {
        await inner.WriteAtomicallyAsync(documentId, bytes, cancellationToken).ConfigureAwait(false);
        if (CobblemonSaveStore.IsEntry(documentId)) services.GetService<PkforgeFolder>()?.RequestSyncAfterWrite();
    }
}
