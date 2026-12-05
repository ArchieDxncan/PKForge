using PKForge.Infrastructure.GoogleDrive;

namespace PKForge.App.Services;

/// <summary>
/// PKForge's Google Drive account: signing in through the browser, and the PKForge folder in My Drive
/// where the cloud copy will live. Needs PKForge's Google client (google-oauth.json: packaged with the
/// build, or put in PKForge's data folder); without one, Drive is not offered.
/// </summary>
public sealed class GoogleDriveService(IGoogleTokenStore tokens)
{
    public const string ClientFile = "google-oauth.json";
    private const string FolderKey = "google-drive.folder";

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(100) };
    private readonly SemaphoreSlim _load = new(1, 1);
    private GoogleAuth? _auth;
    private bool _loaded;
    private readonly Lock _treeGate = new();
    private (string? Account, GoogleDriveTreeAccess Tree)? _tree;

    public bool IsSignedIn => tokens.Load() is not null;

    public string? Email => tokens.Load()?.Email;

    /// <summary>The Drive id of the PKForge folder, once it was found or made.</summary>
    public string? FolderId
    {
        get => Preferences.Default.Get<string?>(FolderKey, null);
        private set
        {
            if (value is null) Preferences.Default.Remove(FolderKey);
            else Preferences.Default.Set(FolderKey, value);
        }
    }

    /// <summary>The sign-in, or null when this build has no Google client.</summary>
    public async Task<GoogleAuth?> AuthAsync()
    {
        await _load.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_loaded) return _auth;
            _loaded = true;
            if (await ClientAsync().ConfigureAwait(false) is { } client) _auth = new GoogleAuth(client, tokens, _http);
            else AppLog.Info("google", $"No {ClientFile}: Google Drive is not offered.");
            return _auth;
        }
        finally
        {
            _load.Release();
        }
    }

    /// <summary>The client: a google-oauth.json in PKForge's data folder first (so a build without one can be
    /// given one), else the one packaged with the build.</summary>
    private static async Task<GoogleOAuthClient?> ClientAsync()
    {
        try
        {
            var local = Path.Combine(FileSystem.AppDataDirectory, ClientFile);
            if (File.Exists(local)) return GoogleOAuthClient.Parse(await File.ReadAllTextAsync(local).ConfigureAwait(false));
        }
        catch (IOException error) { AppLog.Error("google", $"{ClientFile} could not be read", error); }
        try
        {
            await using var packaged = await FileSystem.OpenAppPackageFileAsync(ClientFile).ConfigureAwait(false);
            using var reader = new StreamReader(packaged);
            return GoogleOAuthClient.Parse(await reader.ReadToEndAsync().ConfigureAwait(false));
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or IOException)
        {
            return null;
        }
    }

    /// <summary>Signs in through the system browser. Throws <see cref="GoogleAuthException"/> with Google's reason.</summary>
    public async Task<GoogleAccount> SignInAsync(CancellationToken cancellationToken)
    {
        var auth = await AuthAsync().ConfigureAwait(false) ?? throw new GoogleAuthException("This build of PKForge has no Google client.");
        var account = await auth.SignInAsync(uri => MainThread.InvokeOnMainThreadAsync(() => Launcher.OpenAsync(uri)), cancellationToken).ConfigureAwait(false);
        FolderId = null; // another account may have another folder
        AppLog.Info("google", "Signed in to Google Drive.");
        return account;
    }

    public async Task SignOutAsync()
    {
        if (await AuthAsync().ConfigureAwait(false) is { } auth) await auth.SignOutAsync().ConfigureAwait(false);
        else tokens.Clear();
        FolderId = null;
        AppLog.Info("google", "Signed out of Google Drive.");
    }

    /// <summary>Drive as a folder tree, for the mirror; null when signed out or without a client. One for each
    /// account, kept: it remembers what it just made and binned, which Drive's listing can lag behind.</summary>
    public async Task<GoogleDriveTreeAccess?> TreeAsync()
    {
        if (!IsSignedIn || await AuthAsync().ConfigureAwait(false) is not { } auth) return null;
        var account = Email;
        lock (_treeGate)
        {
            if (_tree is { } held && held.Account == account) return held.Tree;
            var tree = new GoogleDriveTreeAccess(_http, auth);
            _tree = (account, tree);
            return tree;
        }
    }

    /// <summary>Finds or makes the PKForge folder in My Drive and returns its id: the connection check.</summary>
    public async Task<string> EnsureFolderAsync(CancellationToken cancellationToken = default)
    {
        var tree = await TreeAsync().ConfigureAwait(false) ?? throw new GoogleAuthException("Not signed in to Google.", signedOut: true);
        var id = await tree.EnsureFolderAsync("PKForge", cancellationToken, known: FolderId).ConfigureAwait(false);
        FolderId = id;
        return id;
    }

    public static Uri FolderLink(string id) => new($"https://drive.google.com/drive/folders/{Uri.EscapeDataString(id)}");
}
