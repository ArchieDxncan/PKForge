using PKForge.App.Services;
using PKForge.Domain;

namespace PKForge.App.Platforms.Windows;

/// <summary>
/// The emulator scanner on a folder of the Windows file system (the walk and detection are
/// <see cref="EmulatorScanner"/>'s). Nodes are full paths written with '/', the form the save
/// heuristics read; a found save's document id is its ordinary Windows path.
/// </summary>
public sealed class WindowsEmulatorScanner(ISaveEngine engine) : EmulatorScanner(engine)
{
    private static readonly EnumerationOptions Listing = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        // Hidden files too, as a SAF tree lists them. OneDrive's files are reparse points: only
        // linked folders are skipped below, never files.
        AttributesToSkip = FileAttributes.None,
    };

    protected override string ScannerName => nameof(WindowsEmulatorScanner);

    // A folder that is gone scans as an empty one (as a revoked SAF grant does): it stays linked.
    protected override string RootDocId(string treeId) => Node(WindowsPaths.Full(treeId));

    protected override string? DocumentIdOf(string treeId, ChildDocument child) => Native(child.DocId);

    protected override Stream? OpenRead(string documentId) =>
        // Shared: an emulator that is running keeps its save open.
        new FileStream(WindowsPaths.Full(documentId), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    protected override (string? Name, DateTimeOffset? Modified) Describe(string documentId)
    {
        var file = new FileInfo(WindowsPaths.Full(documentId));
        return file.Exists ? (file.Name, new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero)) : (file.Name, null);
    }

    private static long _installEpoch = -1;

    /// <summary>When PKForge's exe was written: an update (or a fresh unzip) is a new install.</summary>
    protected override long InstallEpoch
    {
        get
        {
            if (_installEpoch >= 0) return _installEpoch;
            try
            {
                _installEpoch = Environment.ProcessPath is { } exe ? File.GetLastWriteTimeUtc(exe).Ticks : 0;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                _installEpoch = 0;
            }
            return _installEpoch;
        }
    }

    protected override List<ChildDocument> ListChildren(string treeId, string parentDocId)
    {
        var folder = new DirectoryInfo(Native(parentDocId));
        if (!folder.Exists) return [];
        var results = new List<ChildDocument>();
        try
        {
            foreach (var entry in folder.EnumerateFileSystemInfos("*", Listing))
            {
                var isDirectory = entry.Attributes.HasFlag(FileAttributes.Directory);
                // A junction or a symbolic link could walk in a circle, or into the whole drive.
                if (isDirectory && entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry.LinkTarget is not null) continue;
                var modified = entry.LastWriteTimeUtc;
                results.Add(new ChildDocument(Node(entry.FullName), entry.Name, isDirectory,
                    modified.Year > 1601 ? new DateTimeOffset(modified, TimeSpan.Zero) : null));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // An unreadable folder is skipped like an empty one, as a SAF provider's would be.
        }
        return results;
    }

    private static string Node(string path) => Path.TrimEndingDirectorySeparator(path).Replace('\\', '/');

    private static string Native(string node) => Path.GetFullPath(node.Replace('/', Path.DirectorySeparatorChar));
}
