using Android.Provider;
using PKForge.App.Services;
using PKForge.Domain;
using AndroidUri = Android.Net.Uri;

namespace PKForge.App;

/// <summary>
/// The emulator scanner on a granted SAF tree: nodes are the tree's document ids, read through
/// the ContentResolver (the walk and detection are <see cref="EmulatorScanner"/>'s).
/// </summary>
public sealed class AndroidEmulatorScanner(ISaveEngine engine) : EmulatorScanner(engine)
{
    protected override string ScannerName => nameof(AndroidEmulatorScanner);

    protected override string RootDocId(string treeId)
    {
        var treeUri = Tree(treeId);
        return DocumentsContract.GetTreeDocumentId(treeUri)
            ?? throw new InvalidOperationException("The folder grant has no tree document id.");
    }

    protected override string? DocumentIdOf(string treeId, ChildDocument child) =>
        DocumentsContract.BuildDocumentUriUsingTree(Tree(treeId), child.DocId)?.ToString();

    protected override Stream? OpenRead(string documentId) =>
        Platform.AppContext.ContentResolver?.OpenInputStream(
            AndroidUri.Parse(documentId) ?? throw new ArgumentException("Invalid document URI.", nameof(documentId)));

    protected override (string? Name, DateTimeOffset? Modified) Describe(string documentId)
    {
        var uri = AndroidUri.Parse(documentId) ?? throw new ArgumentException("Invalid document URI.", nameof(documentId));
        var resolver = Platform.AppContext.ContentResolver ?? throw new InvalidOperationException("No ContentResolver.");
        string? name = null;
        DateTimeOffset? modified = null;
        var cursor = resolver.Query(uri, [IOpenableColumns.DisplayName, DocumentsContract.Document.ColumnLastModified], null, null, null);
        try
        {
            if (cursor is not null && cursor.MoveToFirst())
            {
                var nameIndex = cursor.GetColumnIndex(IOpenableColumns.DisplayName);
                if (nameIndex >= 0 && cursor.GetString(nameIndex) is { Length: > 0 } shown) name = shown;
                var modifiedIndex = cursor.GetColumnIndex(DocumentsContract.Document.ColumnLastModified);
                if (modifiedIndex >= 0 && !cursor.IsNull(modifiedIndex))
                    modified = DateTimeOffset.FromUnixTimeMilliseconds(cursor.GetLong(modifiedIndex));
            }
        }
        finally
        {
            ContentCursors.Release(cursor);
        }
        return (name, modified);
    }

    /// <summary>Android's last package update time: zero-once per install, stable after.</summary>
    private static long _installEpoch = -1;

    protected override long InstallEpoch
    {
        get
        {
            if (_installEpoch >= 0) return _installEpoch;
            try
            {
                var context = Platform.AppContext;
                _installEpoch = context.PackageManager!.GetPackageInfo(context.PackageName!, 0)?.LastUpdateTime ?? 0;
            }
            catch
            {
                _installEpoch = 0; // unbustable cache is still better than a crashing scan
            }
            return _installEpoch;
        }
    }

    protected override List<ChildDocument> ListChildren(string treeId, string parentDocId)
    {
        var results = new List<ChildDocument>();
        var childrenUri = DocumentsContract.BuildChildDocumentsUriUsingTree(Tree(treeId), parentDocId);
        if (childrenUri is null) return results;

        string[] projection =
        [
            DocumentsContract.Document.ColumnDocumentId,
            DocumentsContract.Document.ColumnDisplayName,
            DocumentsContract.Document.ColumnMimeType,
            DocumentsContract.Document.ColumnLastModified,
        ];
        var cursor = Platform.AppContext.ContentResolver?.Query(childrenUri, projection, null, null, null);
        if (cursor is null) return results;
        try
        {
            while (cursor.MoveToNext())
            {
                var docId = cursor.GetString(0);
                var name = cursor.GetString(1);
                if (docId is null || name is null) continue;
                var isDirectory = cursor.GetString(2) == DocumentsContract.Document.MimeTypeDir;
                var modifiedMs = cursor.GetLong(3);
                results.Add(new ChildDocument(docId, name, isDirectory,
                    modifiedMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(modifiedMs) : null));
            }
        }
        finally
        {
            ContentCursors.Release(cursor);
        }
        return results;
    }

    private static AndroidUri Tree(string treeId) =>
        AndroidUri.Parse(treeId) ?? throw new ArgumentException("Invalid tree URI.", nameof(treeId));
}
