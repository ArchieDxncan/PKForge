using System.Web;
using PKForge.Domain;
using PKForge.Infrastructure;
using PKForge.Infrastructure.GoogleDrive;
using Xunit;

namespace PKForge.Engine.Tests.GoogleDrive;

/// <summary>Signing in to Google and Drive as a folder tree, against <see cref="FakeGoogle"/>.</summary>
public sealed class GoogleDriveTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pkforge-drive-").FullName;
    private readonly FakeGoogle _google = new();
    private readonly HttpClient _http;

    public GoogleDriveTests() => _http = new HttpClient(_google);

    public void Dispose()
    {
        _http.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private sealed class MemoryTokens : IGoogleTokenStore
    {
        public GoogleAccount? Saved { get; set; }
        public GoogleAccount? Load() => Saved;
        public void Save(GoogleAccount account) => Saved = account;
        public void Clear() => Saved = null;
    }

    /// <summary>Reports straight away, on the sync's own thread (Progress&lt;T&gt; would post them later).</summary>
    private sealed class Inline<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private GoogleDriveTreeAccess Drive() => new(_http, (force, _) => Task.FromResult(_google.ValidToken));

    [Fact]
    public async Task Drive_works_as_a_folder_tree()
    {
        var drive = Drive();
        var tree = await drive.EnsureFolderAsync();
        Assert.Equal(tree, await drive.EnsureFolderAsync()); // found again, not made twice

        await drive.WriteAsync(tree, "Bank/Box 1/025 - Sparky.pk7", new byte[] { 1, 2, 3 });
        await drive.WriteAsync(tree, "Bank/Box 1/001.pk7", new byte[] { 4 });
        await drive.WriteAsync(tree, "Album/photo.png", new byte[] { 5, 6 });
        await drive.WriteAsync(tree, "README.txt", "hi"u8.ToArray());
        Assert.Single(_google.Items, i => i.Name == "Bank" && !i.Trashed);
        Assert.Single(_google.Items, i => i.Name == "Box 1" && !i.Trashed);

        // A fresh access lists it all, page by page, and reads it back.
        var again = Drive();
        var listed = (await again.ListTreeAsync(tree)).OrderBy(e => e.Path, StringComparer.Ordinal).ToList();
        Assert.Equal(["Album/photo.png", "Bank/Box 1/001.pk7", "Bank/Box 1/025 - Sparky.pk7", "README.txt"], listed.Select(e => e.Path));
        Assert.Equal(3, listed.Single(e => e.Path.EndsWith("Sparky.pk7", StringComparison.Ordinal)).Size);
        Assert.Equal(new byte[] { 1, 2, 3 }, await again.ReadAsync(tree, "Bank/Box 1/025 - Sparky.pk7"));

        // Overwritten in place (one file, newer), then binned.
        var before = listed.Single(e => e.Path == "Bank/Box 1/001.pk7").Modified;
        await again.WriteAsync(tree, "Bank/Box 1/001.pk7", new byte[] { 9, 9 });
        Assert.Single(_google.Items, i => i.Name == "001.pk7");
        Assert.True((await again.ListTreeAsync(tree)).Single(e => e.Path == "Bank/Box 1/001.pk7").Modified > before);
        Assert.Equal(new byte[] { 9, 9 }, await Drive().ReadAsync(tree, "Bank/Box 1/001.pk7"));
        Assert.True(await again.DeleteAsync(tree, "Album/photo.png"));
        Assert.False(await again.DeleteAsync(tree, "Album/photo.png"));
        Assert.True(_google.Items.Single(i => i.Name == "photo.png").Trashed); // in the bin, not gone
        Assert.DoesNotContain(await again.ListTreeAsync(tree), e => e.Path == "Album/photo.png");
        await Assert.ThrowsAsync<FileNotFoundException>(async () => await again.ReadAsync(tree, "Album/photo.png"));
    }

    [Fact]
    public async Task Names_with_quotes_and_Google_Docs_are_handled()
    {
        var drive = Drive();
        var tree = await drive.EnsureFolderAsync();
        await drive.WriteAsync(tree, "Bank/Farfetch'd's box/083 - Sir \"Leek\" (1).pk4", new byte[] { 7 });
        _google.Add("Notes", tree, "application/vnd.google-apps.document"); // no bytes to sync
        Assert.Equal(new byte[] { 7 }, await Drive().ReadAsync(tree, "Bank/Farfetch'd's box/083 - Sir \"Leek\" (1).pk4"));
        Assert.Equal(["Bank/Farfetch'd's box/083 - Sir \"Leek\" (1).pk4"], (await Drive().ListTreeAsync(tree)).Select(e => e.Path));
    }

    [Fact]
    public async Task The_PKForge_folder_mirror_syncs_through_Drive_from_one_PC_to_another()
    {
        var drive = Drive();
        var tree = await drive.EnsureFolderAsync();
        var removed = new RecentlyRemovedStore(Path.Combine(_root, "removed"));

        // The first PC's album goes up.
        var first = Path.Combine(_root, "first");
        Directory.CreateDirectory(first);
        File.WriteAllBytes(Path.Combine(first, "a.png"), [1, 2]);
        File.WriteAllBytes(Path.Combine(first, "b.png"), [3]);
        var steps = new List<MirrorProgress>();
        var (report, state) = await FolderMirrorSync.SyncAsync(drive, tree, [new DirectoryMirrorSource("Album/", first, removed)], null, DateTimeOffset.Now,
            progress: new Inline<MirrorProgress>(steps.Add));
        Assert.Null(report.Error);
        Assert.Equal(2, report.Pushed);
        // Each file on the progress screen as it goes, the bar only ever moving forward.
        Assert.Contains(steps, s => s.Text == "Sending Album › a.png (1 of 2)");
        Assert.Contains(steps, s => s.Text == "Sending Album › b.png (2 of 2)");
        Assert.Equal(1, steps[^1].Fraction);
        Assert.Equal(steps.Select(s => s.Fraction).Order(), steps.Select(s => s.Fraction));

        // The second PC, with no album, takes it down.
        var second = Path.Combine(_root, "second");
        Directory.CreateDirectory(second);
        var (down, _) = await FolderMirrorSync.SyncAsync(Drive(), tree, [new DirectoryMirrorSource("Album/", second, removed)], null, DateTimeOffset.Now);
        Assert.Null(down.Error);
        Assert.Equal(2, down.Pulled);
        Assert.Equal(new byte[] { 1, 2 }, File.ReadAllBytes(Path.Combine(second, "a.png")));

        // Nothing changed: the next sync reads nothing from Drive.
        var reads = _google.Requests;
        var (quiet, _) = await FolderMirrorSync.SyncAsync(drive, tree, [new DirectoryMirrorSource("Album/", first, removed)], state, DateTimeOffset.Now);
        Assert.Equal(0, quiet.Pushed + quiet.Pulled);
        Assert.DoesNotContain(_google.Items, i => i.Trashed);
        Assert.True(_google.Requests - reads < 10);
    }

    /// <summary>One PC's PKForge data, as the Drive mirror sees it: an album folder and a presets file.</summary>
    private sealed class Pc(string root)
    {
        public string Album { get; } = Directory.CreateDirectory(Path.Combine(root, "album")).FullName;
        public string Presets { get; } = Path.Combine(root, "item-presets.json");
        public RecentlyRemovedStore Removed { get; } = new(Path.Combine(root, "removed"));
        public MirrorState? State { get; private set; }

        public async Task<MirrorReport> SyncAsync(GoogleDriveTreeAccess drive, string tree)
        {
            IMirrorSource[] sources = [new DirectoryMirrorSource("Album/", Album, Removed), new FileMirrorSource("Items/item-presets.json", Presets, Removed)];
            var (report, state) = await FolderMirrorSync.SyncAsync(drive, tree, sources, State, DateTimeOffset.Now);
            Assert.Null(report.Error);
            State = state;
            return report;
        }
    }

    [Fact]
    public async Task Two_PCs_keep_in_step_through_Drive()
    {
        var tree = await Drive().EnsureFolderAsync();
        var first = new Pc(Path.Combine(_root, "first"));
        var second = new Pc(Path.Combine(_root, "second"));
        File.WriteAllBytes(Path.Combine(first.Album, "a.png"), [1]);
        File.WriteAllText(first.Presets, "{\"a\":1}");
        File.WriteAllBytes(Path.Combine(second.Album, "c.png"), [7]);

        // The first PC goes up; the second PC's first sync is a union: it takes Drive's, sends its own, deletes nothing.
        Assert.Equal(2, (await first.SyncAsync(Drive(), tree)).Pushed);
        var union = await second.SyncAsync(Drive(), tree);
        Assert.Equal((1, 2, 0), (union.Pushed, union.Pulled, union.DeletedRemote + union.MovedToRecentlyRemoved));
        Assert.Equal("{\"a\":1}", File.ReadAllText(second.Presets));
        Assert.Equal(1, (await first.SyncAsync(Drive(), tree)).Pulled);
        Assert.Equal(new byte[] { 7 }, File.ReadAllBytes(Path.Combine(first.Album, "c.png")));

        // An edit and a delete on the second PC reach the first: the deleted photo goes to Drive's bin
        // and to the first PC's Recently removed, never straight away.
        File.WriteAllText(second.Presets, "{\"a\":1,\"b\":2}");
        File.Delete(Path.Combine(second.Album, "a.png"));
        var sent = await second.SyncAsync(Drive(), tree);
        Assert.Equal((1, 1), (sent.Pushed, sent.DeletedRemote));
        Assert.True(_google.Items.Single(i => i.Name == "a.png").Trashed);
        var taken = await first.SyncAsync(Drive(), tree);
        Assert.Equal((1, 1), (taken.Pulled, taken.MovedToRecentlyRemoved));
        Assert.Equal("{\"a\":1,\"b\":2}", File.ReadAllText(first.Presets));
        Assert.False(File.Exists(Path.Combine(first.Album, "a.png")));
        Assert.Single(first.Removed.List(), i => i.FolderPath == "Album/a.png");

        // Changed on both PCs: each keeps its own, and the one that synced second finds the other's beside it in Drive.
        File.WriteAllBytes(Path.Combine(first.Album, "c.png"), [8, 8]);
        File.WriteAllBytes(Path.Combine(second.Album, "c.png"), [9, 9, 9]);
        await first.SyncAsync(Drive(), tree);
        var clash = await second.SyncAsync(Drive(), tree);
        Assert.Equal(["Album/c.png"], clash.Conflicts);
        Assert.Equal(new byte[] { 9, 9, 9 }, File.ReadAllBytes(Path.Combine(second.Album, "c.png")));
        var copy = Assert.Single(_google.Items, i => !i.Trashed && i.Name.StartsWith("c (conflict ", StringComparison.Ordinal));
        Assert.Equal(new byte[] { 8, 8 }, copy.Bytes);
    }

    [Fact]
    public async Task Copies_left_in_a_retired_folder_are_binned_unless_changed_there()
    {
        var drive = Drive();
        var tree = await drive.EnsureFolderAsync();
        var removed = new RecentlyRemovedStore(Path.Combine(_root, "removed"));
        var local = Path.Combine(_root, "here");
        Directory.CreateDirectory(local);
        File.WriteAllBytes(Path.Combine(local, "a.sav"), [1]);
        File.WriteAllBytes(Path.Combine(local, "b.sav"), [2]);
        var (_, state) = await FolderMirrorSync.SyncAsync(drive, tree, [new DirectoryMirrorSource("Saves/", local, removed)], null, DateTimeOffset.Now);

        // Someone edits b.sav in Drive; then PKForge sends these to their new folder.
        await drive.WriteAsync(tree, "Saves/b.sav", new byte[] { 9 });
        var (report, _) = await FolderMirrorSync.SyncAsync(Drive(), tree, [new DirectoryMirrorSource("Restore points/", local, removed)], state, DateTimeOffset.Now);
        Assert.Null(report.Error);
        Assert.NotNull(_google.At(tree, "Restore points/a.sav"));
        Assert.Null(_google.At(tree, "Saves/a.sav")); // PKForge's own copy, as it left it: binned
        Assert.Equal(new byte[] { 9 }, _google.At(tree, "Saves/b.sav")!.Bytes); // changed there: stays
    }

    [Fact]
    public async Task A_turned_away_request_is_sent_again_with_a_fresh_token()
    {
        var tokens = new MemoryTokens { Saved = new GoogleAccount("refresh-1", "trainer@example.com") };
        var auth = new GoogleAuth(new GoogleOAuthClient("client-1", "secret"), tokens, _http);
        var drive = new GoogleDriveTreeAccess(_http, auth);
        var tree = await drive.EnsureFolderAsync();
        Assert.Equal(1, _google.Refreshes); // no access token yet: one from the refresh token

        // Google stops honouring that access token early: one 401, one refresh, and it goes through.
        _google.ValidToken = "access-rotated";
        await drive.WriteAsync(tree, "x.bin", new byte[] { 1 });
        Assert.Equal(1, _google.Unauthorized);
        Assert.Equal(2, _google.Refreshes);
        Assert.NotNull(_google.At(tree, "x.bin"));

        // Revoked in the Google account: signed out here too, plainly.
        _google.RefreshRevoked = true;
        _google.ValidToken = "access-gone";
        var error = await Assert.ThrowsAsync<GoogleAuthException>(async () => await drive.ListTreeAsync(tree));
        Assert.True(error.SignedOut);
        Assert.Null(tokens.Saved);
    }

    [Fact]
    public async Task Signing_in_goes_through_the_browser_and_a_loopback_port()
    {
        var tokens = new MemoryTokens();
        var auth = new GoogleAuth(new GoogleOAuthClient("client-1", "secret"), tokens, _http);
        _google.ExpectedCode = "code-xyz";
        using var browser = new HttpClient();

        var account = await auth.SignInAsync(async page =>
        {
            // What Google's page is asked for.
            var query = HttpUtility.ParseQueryString(page.Query);
            Assert.Equal("accounts.google.com", page.Host);
            Assert.Equal("client-1", query["client_id"]);
            Assert.Contains(GoogleAuth.DriveFileScope, query["scope"]);
            Assert.DoesNotContain("auth/drive ", query["scope"] + " "); // never the whole Drive
            Assert.Equal("S256", query["code_challenge_method"]);
            Assert.Equal("offline", query["access_type"]);
            var redirect = new Uri(query["redirect_uri"]!);
            Assert.Equal("127.0.0.1", redirect.Host);
            _google.ExpectedChallenge = query["code_challenge"];

            // The browser follows Google's redirect back to PKForge (a favicon request first, as browsers do).
            _ = Task.Run(async () =>
            {
                await browser.GetAsync(new Uri(redirect, "favicon.ico"));
                var answer = await browser.GetStringAsync(new Uri(redirect, $"?state={Uri.EscapeDataString(query["state"]!)}&code=code-xyz&scope=email"));
                Assert.Contains("go back to PKForge", answer);
            });
        });

        Assert.Equal("trainer@example.com", account.Email);
        Assert.Equal("refresh-1", tokens.Saved?.RefreshToken);
        Assert.Equal(_google.ValidToken, await auth.AccessTokenAsync()); // the sign-in's own token, no refresh
        Assert.Equal(0, _google.Refreshes);

        await auth.SignOutAsync();
        Assert.Null(tokens.Saved);
        Assert.Equal(["refresh-1"], _google.Revoked);
    }

    [Fact]
    public async Task A_cancelled_or_forged_sign_in_signs_nobody_in()
    {
        var tokens = new MemoryTokens();
        var auth = new GoogleAuth(new GoogleOAuthClient("client-1", null), tokens, _http);
        using var browser = new HttpClient();
        var cancelled = await Assert.ThrowsAsync<GoogleAuthException>(() => auth.SignInAsync(page =>
        {
            var query = HttpUtility.ParseQueryString(page.Query);
            _ = browser.GetAsync(new Uri(new Uri(query["redirect_uri"]!), $"?state={Uri.EscapeDataString(query["state"]!)}&error=access_denied"));
            return Task.CompletedTask;
        }));
        Assert.Contains("cancelled", cancelled.Message);

        var forged = await Assert.ThrowsAsync<GoogleAuthException>(() => auth.SignInAsync(page =>
        {
            var query = HttpUtility.ParseQueryString(page.Query);
            _ = browser.GetAsync(new Uri(new Uri(query["redirect_uri"]!), "?state=someone-else&code=code-xyz"));
            return Task.CompletedTask;
        }));
        Assert.Contains("did not match", forged.Message);
        Assert.Null(tokens.Saved);
    }

    [Fact]
    public void Pkce_and_the_client_file_read_as_Google_writes_them()
    {
        // RFC 7636, appendix B.
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", Pkce.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
        var (verifier, challenge) = Pkce.Create();
        Assert.InRange(verifier.Length, 43, 128);
        Assert.Equal(challenge, Pkce.Challenge(verifier));

        // The file Google's console downloads for a Desktop app client, and PKForge's own form.
        var console = GoogleOAuthClient.Parse("{\"installed\":{\"client_id\":\"123.apps.googleusercontent.com\",\"client_secret\":\"GOCSPX-x\",\"redirect_uris\":[\"http://localhost\"]}}");
        Assert.Equal(new GoogleOAuthClient("123.apps.googleusercontent.com", "GOCSPX-x"), console);
        Assert.Equal("abc", GoogleOAuthClient.Parse("{\"client_id\":\"abc\"}")?.ClientId);
        Assert.Null(GoogleOAuthClient.Parse("not json"));
        Assert.Null(GoogleOAuthClient.Parse("{}"));
    }
}
