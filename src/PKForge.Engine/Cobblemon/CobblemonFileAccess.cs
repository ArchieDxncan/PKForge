using System.Collections.Concurrent;
using PKForge.Domain;

namespace PKForge.Engine.Cobblemon;

/// <summary>
/// Opens Home's Cobblemon entries (<c>cobblemon:&lt;id&gt;</c>) as one document: a save's party
/// and PC files, or a Legacy Transporter folder's .json files, are read into a
/// <see cref="CobblemonPack"/>, and a pack written back goes out to those files again. Every other
/// document goes straight to the platform's own access, so backups, restore points and safe
/// writes work for Cobblemon entries as they do for any save.
/// </summary>
public sealed class CobblemonFileAccess(ISaveFileAccess inner, CobblemonSaveStore store, IFolderFileAccess? folders,
    CobblemonPlayerNames? playerNames = null) : ISaveFileAccess
{
    /// <summary>The .json files each legacy entry held when last read or written: the ones a
    /// Pokémon moved out of the entry leaves behind, to delete.</summary>
    private readonly ConcurrentDictionary<string, HashSet<string>> _legacyNames = new();

    public async ValueTask<ReadOnlyMemory<byte>> ReadAsync(string documentId, CancellationToken cancellationToken = default)
    {
        if (!CobblemonSaveStore.IsEntry(documentId)) return await inner.ReadAsync(documentId, cancellationToken).ConfigureAwait(false);
        var entry = Entry(documentId);
        if (entry.CopyPath is { } copy) return await File.ReadAllBytesAsync(copy, cancellationToken).ConfigureAwait(false);
        var pack = entry.Kind == CobblemonPackKind.Legacy
            ? await ReadLegacyAsync(entry, cancellationToken).ConfigureAwait(false)
            : await ReadSaveAsync(entry, cancellationToken).ConfigureAwait(false);
        return pack.Write();
    }

    public async ValueTask WriteAtomicallyAsync(string documentId, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
    {
        if (!CobblemonSaveStore.IsEntry(documentId))
        {
            await inner.WriteAtomicallyAsync(documentId, bytes, cancellationToken).ConfigureAwait(false);
            return;
        }
        var entry = Entry(documentId);
        var pack = CobblemonPack.Read(bytes.Span);
        if (entry.CopyPath is { } copy)
        {
            // PKForge's own copy: the whole pack, replaced in one step.
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(copy))!);
            await File.WriteAllBytesAsync(copy + ".tmp", bytes.ToArray(), cancellationToken).ConfigureAwait(false);
            File.Move(copy + ".tmp", copy, overwrite: true);
            return;
        }
        if (entry.Kind == CobblemonPackKind.Legacy) await WriteLegacyAsync(entry, pack, cancellationToken).ConfigureAwait(false);
        else await WriteSaveAsync(entry, pack, cancellationToken).ConfigureAwait(false);
    }

    private CobblemonEntry Entry(string documentId) =>
        store.Get(documentId) ?? throw new FileNotFoundException("This Cobblemon save is no longer on the Transporter list.");

    private async ValueTask<CobblemonPack> ReadSaveAsync(CobblemonEntry entry, CancellationToken cancellationToken)
    {
        var files = new List<CobblemonPackFile>();
        if (entry.PartyPath is { } party)
            files.Add(new(CobblemonPackFile.Party, FileName(party), (await inner.ReadAsync(party, cancellationToken).ConfigureAwait(false)).ToArray()));
        if (entry.PcPath is { } pc)
            files.Add(new(CobblemonPackFile.Pc, FileName(pc), (await inner.ReadAsync(pc, cancellationToken).ConfigureAwait(false)).ToArray()));
        if (files.Count == 0) throw new InvalidDataException("This Cobblemon save has no party or PC file.");
        var players = PlayerNames(entry.PartyPath, entry.PcPath);
        // Trainers no name cache beside the save knows: asked of Mojang, as Transporter 1 did.
        if (playerNames is not null)
        {
            var unknown = files.SelectMany(f => PlayerTrainers(f.Bytes)).Where(uuid => !players.ContainsKey(uuid)).ToList();
            if (unknown.Count > 0)
                foreach (var (uuid, name) in await playerNames.ResolveAsync(unknown, cancellationToken).ConfigureAwait(false))
                    players[uuid] = name;
        }
        return new CobblemonPack
        {
            Kind = CobblemonPackKind.Save,
            Boxes = entry.Boxes,
            Players = players,
            Files = files,
        };
    }

    private async ValueTask WriteSaveAsync(CobblemonEntry entry, CobblemonPack pack, CancellationToken cancellationToken)
    {
        // The PC first: a party written alone can never lose a Pokémon that moved to the PC.
        foreach (var (role, path) in new[] { (CobblemonPackFile.Pc, entry.PcPath), (CobblemonPackFile.Party, entry.PartyPath) })
        {
            if (path is null || pack.File(role) is not { } file) continue;
            ReadOnlyMemory<byte> now;
            try { now = await inner.ReadAsync(path, cancellationToken).ConfigureAwait(false); }
            catch (IOException) { now = ReadOnlyMemory<byte>.Empty; }
            // An unchanged file is left alone, so Minecraft sees nothing new in it.
            if (now.Span.SequenceEqual(file.Bytes)) continue;
            await inner.WriteAtomicallyAsync(path, file.Bytes, cancellationToken).ConfigureAwait(false);
        }
    }

    private async ValueTask<CobblemonPack> ReadLegacyAsync(CobblemonEntry entry, CancellationToken cancellationToken)
    {
        var access = folders ?? throw new NotSupportedException("Folders cannot be opened here.");
        var folder = entry.FolderId ?? throw new InvalidDataException("This Transporter entry has no folder.");
        var files = new List<CobblemonPackFile>();
        var players = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var document in (await access.ListFilesAsync(folder, cancellationToken).ConfigureAwait(false)).OrderBy(d => d.DisplayName, StringComparer.Ordinal))
        {
            var name = document.DisplayName;
            if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
            var bytes = (await access.ReadFileAsync(document.DocumentId, cancellationToken).ConfigureAwait(false)).ToArray();
            // Transporter 1's own name cache sits beside the Pokémon: it names their trainers.
            if (name.Equals("hyphens.json", StringComparison.OrdinalIgnoreCase) || name.Equals("usercache.json", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var (uuid, player) in CobblemonPack.ReadPlayerNames(bytes)) players[uuid] = player;
                continue;
            }
            files.Add(new(CobblemonPackFile.Mon, name, bytes));
        }
        _legacyNames[entry.Id] = [.. files.Select(f => f.Name)];
        return new CobblemonPack { Kind = CobblemonPackKind.Legacy, Boxes = entry.Boxes, Players = players, Files = files };
    }

    private async ValueTask WriteLegacyAsync(CobblemonEntry entry, CobblemonPack pack, CancellationToken cancellationToken)
    {
        var access = folders ?? throw new NotSupportedException("Folders cannot be written here.");
        var folder = entry.FolderId ?? throw new InvalidDataException("This Transporter entry has no folder.");
        var onDisk = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var document in await access.ListFilesAsync(folder, cancellationToken).ConfigureAwait(false))
            onDisk[document.DisplayName] = document.DocumentId;

        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in pack.Files.Where(f => f.Role == CobblemonPackFile.Mon))
        {
            written.Add(file.Name);
            if (onDisk.TryGetValue(file.Name, out var id))
            {
                var now = await access.ReadFileAsync(id, cancellationToken).ConfigureAwait(false);
                if (now.Span.SequenceEqual(file.Bytes)) continue;
            }
            await access.WriteFileAsync(folder, file.Name, file.Bytes, cancellationToken).ConfigureAwait(false);
        }

        // Pokémon that left the entry: their files go, but only files this entry itself held.
        if (_legacyNames.TryGetValue(entry.Id, out var held) && access is IFolderTreeAccess tree)
        {
            foreach (var name in held.Where(n => !written.Contains(n) && onDisk.ContainsKey(n)))
                await tree.DeleteAsync(folder, name, cancellationToken).ConfigureAwait(false);
        }
        _legacyNames[entry.Id] = written;
    }

    /// <summary>The UUIDs of the players who are trainers of the file's Pokémon.</summary>
    private static IEnumerable<string> PlayerTrainers(byte[] file)
    {
        if (!Nbt.TryRead(file, out var root) || root is null) return [];
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Walk(NbtCompound compound)
        {
            foreach (var (_, tag) in compound.Entries)
            {
                if (tag is not NbtCompound child) continue;
                if (child.Has("Species"))
                {
                    if ((child.GetString("PokemonOriginalTrainerType") ?? "").Equals("PLAYER", StringComparison.OrdinalIgnoreCase)
                        && child.GetString("PokemonOriginalTrainer") is { Length: > 0 } uuid)
                        found.Add(uuid);
                }
                else Walk(child);
            }
        }
        Walk(root);
        return found;
    }

    private static string FileName(string path)
    {
        var name = Path.GetFileName(Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsFile ? uri.LocalPath : path);
        return string.IsNullOrEmpty(name) ? path : name;
    }

    /// <summary>Players' names from the world's server: the usercache.json in a folder above the
    /// save files (or a hyphens.json from Transporter 1). Paths that are not plain files give none.</summary>
    private static Dictionary<string, string> PlayerNames(params string?[] paths)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (path is null) continue;
            try
            {
                var folder = Path.GetDirectoryName(Path.GetFullPath(path));
                for (var depth = 0; folder is not null && depth < 6; depth++, folder = Path.GetDirectoryName(folder))
                {
                    foreach (var cache in new[] { "usercache.json", "hyphens.json" })
                    {
                        var file = Path.Combine(folder, cache);
                        if (!File.Exists(file)) continue;
                        foreach (var (uuid, player) in CobblemonPack.ReadPlayerNames(File.ReadAllBytes(file))) names.TryAdd(uuid, player);
                    }
                    if (names.Count > 0) return names;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // A document provider's id, not a path: no names, the profile's name is used.
            }
        }
        return names;
    }
}
