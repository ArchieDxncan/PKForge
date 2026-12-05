using PKForge.Domain;
using PKForge.Infrastructure;
using PKForge.Infrastructure.GoogleDrive;
using Xunit;

namespace PKForge.Engine.Tests.GoogleDrive;

/// <summary>Game saves through Drive: the PC with the game sends them up and takes edits back; a PC
/// without the game opens and edits them.</summary>
public sealed class CloudSavesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pkforge-cloud-saves-").FullName;
    private readonly FakeGoogle _google = new();
    private readonly HttpClient _http;

    public CloudSavesTests() => _http = new HttpClient(_google);

    public void Dispose()
    {
        _http.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private GoogleDriveTreeAccess Drive() => new(_http, (force, _) => Task.FromResult(_google.ValidToken));

    /// <summary>The gaming PC's library: saves in memory, a restore point taken before every write-back.</summary>
    private sealed class Games : ICloudSaveHost
    {
        public Dictionary<string, (string Game, string File, byte[] Bytes)> Saves { get; } = [];
        public List<(string DocumentId, byte[] Before)> RestorePoints { get; } = [];
        public string? OpenNow { get; set; }

        IReadOnlyList<CloudSaveCandidate> ICloudSaveHost.Saves() => [.. Saves.Select(p => new CloudSaveCandidate(p.Key, p.Value.Game, p.Value.File))];

        public ValueTask<byte[]> ReadAsync(string documentId, CancellationToken cancellationToken) => ValueTask.FromResult(Saves[documentId].Bytes);

        public ValueTask<string?> WriteBackAsync(string documentId, byte[] bytes, CancellationToken cancellationToken)
        {
            if (OpenNow == documentId) return ValueTask.FromResult<string?>("open in PKForge now");
            RestorePoints.Add((documentId, Saves[documentId].Bytes));
            Saves[documentId] = Saves[documentId] with { Bytes = bytes };
            return ValueTask.FromResult<string?>(null);
        }
    }

    private sealed class GamingPc(Games games, CloudSaveChoices choices)
    {
        private MirrorState? _state;

        public async Task<MirrorReport> SyncAsync(GoogleDriveTreeAccess drive, string tree)
        {
            var (report, state) = await FolderMirrorSync.SyncAsync(drive, tree, [new GameSavesMirrorSource(games, choices, "Gaming PC")], _state, DateTimeOffset.Now);
            Assert.Null(report.Error);
            _state = state;
            return report;
        }
    }

    [Fact]
    public async Task A_save_is_edited_on_a_PC_without_the_game_and_goes_back_into_it()
    {
        var tree = await Drive().EnsureFolderAsync();
        var games = new Games();
        games.Saves["C:/emu/emerald.sav"] = ("Emerald", "emerald.sav", [1, 1]);
        games.Saves["C:/emu/b2.sav"] = ("Black 2", "b2.sav", [2, 2]);
        var choices = new CloudSaveChoices(Path.Combine(_root, "gaming", "cloud-saves.json"));
        var gaming = new GamingPc(games, choices);
        Assert.Equal(2, (await gaming.SyncAsync(Drive(), tree)).Pushed);

        // The laptop has no games: it sees the gaming PC's saves, never its own folder.
        var laptop = new CloudSaveLibrary(Drive(), _ => Task.FromResult(tree), Path.Combine(_root, "laptop"), "Laptop");
        var listed = await laptop.ListAsync();
        Assert.Equal(["Cloud saves/Gaming PC/Black 2/b2.sav", "Cloud saves/Gaming PC/Emerald/emerald.sav"], listed.Select(s => s.Path).Order(StringComparer.Ordinal));
        var emerald = listed.Single(s => s.GameLabel == "Emerald");
        Assert.Equal(("Gaming PC", "emerald.sav"), (emerald.Device, emerald.FileName));
        Assert.Empty(await new CloudSaveLibrary(Drive(), _ => Task.FromResult(tree), Path.Combine(_root, "self"), "Gaming PC").ListAsync());

        // Edited there; the gaming PC writes it into the game, a restore point first.
        var access = new CloudSaveFileAccess(new ThrowingAccess(), () => laptop);
        Assert.Equal(new byte[] { 1, 1 }, (await access.ReadAsync(emerald.DocumentId)).ToArray());
        await access.WriteAtomicallyAsync(emerald.DocumentId, new byte[] { 5, 5 });
        Assert.False(await laptop.IsNewerAsync(emerald.Path));
        var back = await gaming.SyncAsync(Drive(), tree);
        Assert.Equal(1, back.Pulled);
        Assert.Equal(new byte[] { 5, 5 }, games.Saves["C:/emu/emerald.sav"].Bytes);
        var point = Assert.Single(games.RestorePoints);
        Assert.Equal("C:/emu/emerald.sav", point.DocumentId);
        Assert.Equal(new byte[] { 1, 1 }, point.Before);

        // Open in PKForge on the gaming PC: left alone, and written at a later sync.
        await laptop.SaveAsync(emerald.Path, [6, 6]);
        games.OpenNow = "C:/emu/emerald.sav";
        Assert.Single((await gaming.SyncAsync(Drive(), tree)).LeftAlone);
        Assert.Equal(new byte[] { 5, 5 }, games.Saves["C:/emu/emerald.sav"].Bytes);
        games.OpenNow = null;
        Assert.Equal(1, (await gaming.SyncAsync(Drive(), tree)).Pulled);
        Assert.Equal(new byte[] { 6, 6 }, games.Saves["C:/emu/emerald.sav"].Bytes);

        // The game saved while the laptop edited too: nothing is overwritten. The game's save keeps the
        // path, the laptop's edit stays in the cloud as a conflict copy, and the laptop is told.
        await laptop.SaveAsync(emerald.Path, [7, 7]);
        games.Saves["C:/emu/emerald.sav"] = games.Saves["C:/emu/emerald.sav"] with { Bytes = [8, 8, 8] };
        var clash = await gaming.SyncAsync(Drive(), tree);
        Assert.Equal(["Cloud saves/Gaming PC/Emerald/emerald.sav"], clash.Conflicts);
        Assert.Equal(new byte[] { 8, 8, 8 }, games.Saves["C:/emu/emerald.sav"].Bytes);
        Assert.Equal(new byte[] { 7, 7 }, Assert.Single(_google.Items, i => !i.Trashed && i.Name.StartsWith("emerald (conflict ", StringComparison.Ordinal)).Bytes);
        Assert.True(await laptop.IsNewerAsync(emerald.Path));
        await Assert.ThrowsAsync<CloudSaveConflictException>(() => laptop.SaveAsync(emerald.Path, [9]));
        Assert.Equal(new byte[] { 8, 8, 8 }, await laptop.OpenAsync(emerald.Path)); // opened again: the newer copy
        await laptop.SaveAsync(emerald.Path, [9]);

        // Turned off on the gaming PC: it stops syncing, and its cloud copy stays where it is.
        choices.SetOn("C:/emu/b2.sav", false);
        games.Saves["C:/emu/b2.sav"] = games.Saves["C:/emu/b2.sav"] with { Bytes = [3, 3, 3] };
        var off = await gaming.SyncAsync(Drive(), tree);
        Assert.Equal(0, off.DeletedRemote);
        Assert.Equal(new byte[] { 2, 2 }, _google.At(tree, "Cloud saves/Gaming PC/Black 2/b2.sav")!.Bytes);
        Assert.False(choices.IsOn("C:/emu/b2.sav"));
    }

    [Fact]
    public async Task A_conflict_is_settled_by_the_player_and_Drive_says_when_anything_changed()
    {
        var drive = Drive();
        var tree = await drive.EnsureFolderAsync();
        var games = new Games();
        games.Saves["C:/emu/emerald.sav"] = ("Emerald", "emerald.sav", [1]);
        var choices = new CloudSaveChoices(Path.Combine(_root, "gaming", "cloud-saves.json"));
        var gaming = new GamingPc(games, choices);
        await gaming.SyncAsync(Drive(), tree);

        // The live check: quiet while nothing changes, then the laptop's edit shows.
        await drive.WriteAsync(tree, "Bank/.pkforge-bank.json", "{}"u8.ToArray());
        var token = await drive.ChangesTokenAsync();
        await drive.WriteAsync(tree, "Bank/.pkforge-bank.json", "{ }"u8.ToArray()); // rewritten every sync: no change
        var (quiet, next) = await drive.ChangedSinceAsync(token);
        Assert.False(quiet);
        var laptop = new CloudSaveLibrary(Drive(), _ => Task.FromResult(tree), Path.Combine(_root, "laptop"), "Laptop");
        var path = (await laptop.ListAsync()).Single().Path;
        await laptop.OpenAsync(path);
        await laptop.SaveAsync(path, [7]);
        Assert.True((await drive.ChangedSinceAsync(next)).Changed);

        // The game saved too: a conflict, which the player settles by taking the laptop's edit.
        games.Saves["C:/emu/emerald.sav"] = games.Saves["C:/emu/emerald.sav"] with { Bytes = [8] };
        Assert.Single((await gaming.SyncAsync(Drive(), tree)).Conflicts);
        var conflict = Assert.Single(await GameSaveConflicts.FindAsync(Drive(), tree, games, choices, "Gaming PC"));
        Assert.Equal(("C:/emu/emerald.sav", "Emerald", "Cloud saves/Gaming PC/Emerald/emerald.sav"), (conflict.DocumentId, conflict.GameLabel, conflict.Path));
        Assert.Null(await GameSaveConflicts.SettleAsync(Drive(), tree, games, conflict, takeCloud: true));
        Assert.Equal(new byte[] { 7 }, games.Saves["C:/emu/emerald.sav"].Bytes);
        Assert.Equal(new byte[] { 8 }, Assert.Single(games.RestorePoints).Before);
        Assert.Empty(await GameSaveConflicts.FindAsync(Drive(), tree, games, choices, "Gaming PC"));
        Assert.Equal(1, (await gaming.SyncAsync(Drive(), tree)).Pushed);
        Assert.Equal(new byte[] { 7 }, _google.At(tree, path)!.Bytes);
        Assert.Empty((await gaming.SyncAsync(Drive(), tree)).LeftAlone);
    }

    [Fact]
    public async Task Saves_never_share_a_folder_with_other_synced_data()
    {
        // The custom game art syncs under "Games/": saves there were taken by it and refused.
        Assert.Null(FolderMirrorSync.Overlap([
            "Bank/", "Album/", HistoryMirrorSource.Root, CustomGameArt.MirrorPrefix, "Items/item-presets.json", "Pokemon/mon-presets.json",
            ItemBankMirrorSource.FolderPath, NationalDexMirrorSource.FolderPath, AchievementMirrorSource.FolderPath, "Walker/walk.json",
            PinnedSavesMirrorSource.Root, SettingsSync.FolderPath, GameSavesMirrorSource.DeviceRoot("Gaming PC")]));
        Assert.Equal(("Games/", "Games/Gaming PC/"), FolderMirrorSync.Overlap(["Games/", "Games/Gaming PC/"]));
        Assert.Equal(("Items/x.json", "items/X.json"), FolderMirrorSync.Overlap(["Items/x.json", "items/X.json"]));

        // A sync set up like that stops before it touches anything.
        var tree = await Drive().EnsureFolderAsync();
        var removed = new RecentlyRemovedStore(Path.Combine(_root, "removed"));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => FolderMirrorSync.SyncAsync(Drive(), tree,
            [new DirectoryMirrorSource("Games/", Path.Combine(_root, "art"), removed), new DirectoryMirrorSource("Games/PC/", Path.Combine(_root, "saves"), removed)],
            null, DateTimeOffset.Now));
        Assert.Contains("nothing was synced", error.Message);
        Assert.DoesNotContain(_google.Items, i => i.Name == "README.txt");
    }

    [Fact]
    public void Each_save_keeps_the_path_it_was_given()
    {
        var choices = new CloudSaveChoices(Path.Combine(_root, "choices.json"));
        var first = choices.PathsFor([new CloudSaveCandidate("a", "Emerald", "game.sav"), new CloudSaveCandidate("b", "Emerald", "game.sav")], "Cloud saves/PC/");
        Assert.Equal("Cloud saves/PC/Emerald/game.sav", first["a"]);
        Assert.Equal("Cloud saves/PC/Emerald/game (2).sav", first["b"]);
        // Renamed in the library, read again from disk: the same paths.
        var again = new CloudSaveChoices(Path.Combine(_root, "choices.json")).PathsFor([new CloudSaveCandidate("b", "My Emerald", "game.sav")], "Cloud saves/PC/");
        Assert.Equal("Cloud saves/PC/Emerald/game (2).sav", again["b"]);
    }

    private sealed class ThrowingAccess : ISaveFileAccess
    {
        public ValueTask<ReadOnlyMemory<byte>> ReadAsync(string documentId, CancellationToken cancellationToken = default) => throw new InvalidOperationException(documentId);
        public ValueTask WriteAtomicallyAsync(string documentId, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default) => throw new InvalidOperationException(documentId);
    }
}
