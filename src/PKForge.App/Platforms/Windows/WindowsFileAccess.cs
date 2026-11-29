using PKForge.Domain;
using PKForge.Infrastructure;

namespace PKForge.App.Platforms.Windows;

/// <summary>
/// Save documents on Windows are plain file paths: no document provider stands between
/// PKForge and the file. Writes go to a flushed temporary file beside the save and are renamed
/// over it, so a crash leaves the old save or the new one, never half of one. An emulator that
/// holds the save open without letting it be replaced gets an in-place overwrite instead, the
/// way Android's document providers are written.
/// </summary>
public sealed class WindowsFileAccess : ISaveFileAccess
{
    public async ValueTask<ReadOnlyMemory<byte>> ReadAsync(string documentId, CancellationToken cancellationToken = default) =>
        await File.ReadAllBytesAsync(WindowsPaths.Full(documentId), cancellationToken).ConfigureAwait(false);

    public async ValueTask WriteAtomicallyAsync(string documentId, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
    {
        var path = WindowsPaths.Full(documentId);
        if (!File.Exists(path)) throw new FileNotFoundException("The save is not there any more.", path);
        try
        {
            await AtomicFile.WriteAsync(path, bytes, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException error) when (error is not FileNotFoundException and not DirectoryNotFoundException)
        {
            // Sharing violation: the emulator keeps the file open but lets it be written.
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 1 << 16, useAsync: true);
            stream.SetLength(0);
            await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            stream.Flush(flushToDisk: true);
        }
    }
}

/// <summary>Files directly inside, and the whole tree below, a folder picked on Windows.</summary>
public sealed class WindowsFolderFileAccess : IFolderFileAccess, IFolderTreeAccess
{
    public ValueTask<IReadOnlyList<PickedDocument>> ListFilesAsync(string treeId, CancellationToken cancellationToken = default) =>
        new(Task.Run<IReadOnlyList<PickedDocument>>(() =>
            new DirectoryInfo(WindowsPaths.Full(treeId)).EnumerateFiles()
                .Where(file => !file.Attributes.HasFlag(FileAttributes.Directory))
                .Select(file => new PickedDocument(file.FullName, file.Name))
                .ToList(), cancellationToken));

    public async ValueTask<ReadOnlyMemory<byte>> ReadFileAsync(string documentId, CancellationToken cancellationToken = default) =>
        await File.ReadAllBytesAsync(WindowsPaths.Full(documentId), cancellationToken).ConfigureAwait(false);

    public async ValueTask WriteFileAsync(string treeId, string fileName, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
    {
        var folder = WindowsPaths.Full(treeId);
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("The folder is not there any more.");
        await AtomicFile.WriteAsync(Path.Combine(folder, WindowsPaths.SafeName(fileName)), bytes, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<string> WriteBesideAsync(string documentId, string fileName, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
    {
        var folder = Path.GetDirectoryName(WindowsPaths.Full(documentId))
            ?? throw new NotSupportedException("This file's folder cannot be written to.");
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("The folder is not there any more.");
        var taken = Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName).OfType<string>().ToList();
        var free = SaveInsights.FreeFileName(WindowsPaths.SafeName(fileName), taken);
        var target = Path.Combine(folder, free);
        // CreateNew: never over a file that appeared since the listing.
        await using (var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
        {
            await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            stream.Flush(flushToDisk: true);
        }
        return free;
    }

    public ValueTask<IReadOnlyList<FolderEntry>> ListTreeAsync(string treeId, CancellationToken cancellationToken = default) =>
        new(Task.Run<IReadOnlyList<FolderEntry>>(() =>
        {
            var root = new DirectoryInfo(WindowsPaths.Full(treeId));
            if (!root.Exists) throw new DirectoryNotFoundException("The folder is not there any more.");
            var found = new List<FolderEntry>();
            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.None };
            var pending = new Stack<DirectoryInfo>([root]);
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var entry in pending.Pop().EnumerateFileSystemInfos("*", options))
                {
                    if (entry is DirectoryInfo folder)
                    {
                        // Never through a junction or a symbolic link; OneDrive's own folders are walked.
                        if (!folder.Attributes.HasFlag(FileAttributes.ReparsePoint) || folder.LinkTarget is null) pending.Push(folder);
                        continue;
                    }
                    var file = (FileInfo)entry;
                    // Relative paths use '/', as the mirror's own paths do on every platform.
                    var relative = Path.GetRelativePath(root.FullName, file.FullName).Replace('\\', '/');
                    found.Add(new FolderEntry(relative, file.Length, new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero)));
                }
            }
            return found;
        }, cancellationToken));

    public async ValueTask<byte[]> ReadAsync(string treeId, string path, CancellationToken cancellationToken = default)
    {
        var file = Below(treeId, path);
        if (!File.Exists(file)) throw new FileNotFoundException($"{path} is not in the folder any more.");
        return await File.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask WriteAsync(string treeId, string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default) =>
        await AtomicFile.WriteAsync(Below(treeId, path), bytes, cancellationToken).ConfigureAwait(false);

    public ValueTask<bool> DeleteAsync(string treeId, string path, CancellationToken cancellationToken = default)
    {
        var file = Below(treeId, path);
        if (!File.Exists(file)) return ValueTask.FromResult(false);
        File.Delete(file);
        return ValueTask.FromResult(true);
    }

    /// <summary>The file at a mirror path inside the folder; a path that climbs out of it is refused.</summary>
    private static string Below(string treeId, string path)
    {
        var root = Path.TrimEndingDirectorySeparator(WindowsPaths.Full(treeId));
        var full = Path.GetFullPath(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The path leaves the linked folder.", nameof(path));
        return full;
    }
}

/// <summary>File-path helpers shared by the Windows services.</summary>
internal static class WindowsPaths
{
    /// <summary>A document or folder id as a full Windows path (ids are paths; a file: URI is accepted too).</summary>
    public static string Full(string id)
    {
        if (Uri.TryCreate(id, UriKind.Absolute, out var uri) && uri.IsFile) id = uri.LocalPath;
        return Path.GetFullPath(id);
    }

    /// <summary>A file name Windows accepts: reserved characters become '_'.</summary>
    public static string SafeName(string fileName)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(fileName.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).TrimEnd(' ', '.');
        return safe.Length == 0 ? "file" : safe;
    }
}
