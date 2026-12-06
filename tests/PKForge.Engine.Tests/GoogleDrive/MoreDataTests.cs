using PKForge.Domain;
using PKForge.Infrastructure;
using PKForge.Infrastructure.GoogleDrive;
using Xunit;

namespace PKForge.Engine.Tests.GoogleDrive;

/// <summary>The identity trail, carried forms, Cobblemon originals, the HOME dump and the shelf cards,
/// between two PCs through Drive.</summary>
public sealed class MoreDataTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pkforge-more-data-").FullName;
    private readonly FakeGoogle _google = new();
    private readonly HttpClient _http;

    public MoreDataTests() => _http = new HttpClient(_google);

    public void Dispose()
    {
        _http.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private GoogleDriveTreeAccess Drive() => new(_http, (force, _) => Task.FromResult(_google.ValidToken));

    private string Folder(string name) => Path.Combine(_root, name);

    /// <summary>One PC: its sources (made again for each sync, as the app does) and what it last agreed with Drive.</summary>
    private sealed class Pc(Func<IReadOnlyList<IMirrorSource>> sources)
    {
        private MirrorState? _state;

        public async Task<MirrorReport> SyncAsync(GoogleDriveTreeAccess drive, string tree)
        {
            var (report, state) = await FolderMirrorSync.SyncAsync(drive, tree, sources(), _state, DateTimeOffset.Now);
            Assert.Null(report.Error);
            _state = state;
            return report;
        }
    }

    private static async Task SettleAsync(GoogleDriveTreeAccess drive, string tree, params Pc[] pcs)
    {
        for (var round = 0; round < 2; round++)
            foreach (var pc in pcs)
                await pc.SyncAsync(drive, tree);
    }

    [Fact]
    public async Task The_identity_trail_ends_up_with_every_pair_and_one_file()
    {
        var tree = await Drive().EnsureFolderAsync();
        var trailA = new FileIdentityTrail(Path.Combine(Folder("a"), FileIdentityTrail.FileName));
        var trailB = new FileIdentityTrail(Path.Combine(Folder("b"), FileIdentityTrail.FileName));
        trailA.Link([("a1", "a2")]);
        trailB.Link([("b1", "b2"), ("a2", "a1")]);
        IReadOnlyList<IMirrorSource> Sources(FileIdentityTrail trail) =>
            [new MergingFileMirrorSource("Pokemon/identity-trail.json", trail.ReadBytes, FileIdentityTrail.IsTrail, trail.MergeIn)];
        var a = new Pc(() => Sources(trailA));
        var b = new Pc(() => Sources(trailB));

        await SettleAsync(Drive(), tree, a, b);

        Assert.Equal(trailA.ReadBytes(), trailB.ReadBytes());
        Assert.Contains("b2", trailA.Group("b1"));
        Assert.Contains("a2", trailB.Group("a1"));
        // Settled: nothing more goes either way.
        var again = await a.SyncAsync(Drive(), tree);
        Assert.Equal((0, 0), (again.Pushed, again.Pulled));
        Assert.Equal(2, new FileIdentityTrail(Path.Combine(Folder("a"), FileIdentityTrail.FileName)).Pairs.Count);
    }

    [Fact]
    public async Task Carried_forms_of_both_PCs_are_kept()
    {
        var tree = await Drive().EnsureFolderAsync();
        var formsA = new FileCarriedForms(Path.Combine(Folder("a"), "carried-forms.json"));
        var formsB = new FileCarriedForms(Path.Combine(Folder("b"), "carried-forms.json"));
        formsA.Keep("00000001AAAAAAAA", new CarriedForm(25, "Rock Star"));
        formsB.Keep("00000002BBBBBBBB", new CarriedForm(25, "Original Cap"));
        IReadOnlyList<IMirrorSource> Sources(FileCarriedForms forms) =>
            [new MergingFileMirrorSource("Pokemon/carried-forms.json", forms.ReadBytes, FileCarriedForms.IsCarriedForms, forms.MergeIn)];
        var a = new Pc(() => Sources(formsA));
        var b = new Pc(() => Sources(formsB));

        await SettleAsync(Drive(), tree, a, b);

        Assert.Equal(formsA.ReadBytes(), formsB.ReadBytes());
        Assert.Equal("Original Cap", formsA.Find("00000002BBBBBBBB")?.Name);
        Assert.Equal("Rock Star", formsB.Find("00000001AAAAAAAA")?.Name);
        // A form kept after the merge is not lost to the merged copy held in memory.
        formsB.Keep("00000003CCCCCCCC", new CarriedForm(479, "Wash"));
        await SettleAsync(Drive(), tree, b, a);
        Assert.Equal("Wash", formsA.Find("00000003CCCCCCCC")?.Name);
    }

    [Fact]
    public async Task A_file_changed_on_both_PCs_keeps_one_copy_and_no_conflict_copy()
    {
        var tree = await Drive().EnsureFolderAsync();
        Directory.CreateDirectory(Folder("a"));
        Directory.CreateDirectory(Folder("b"));
        File.WriteAllBytes(Path.Combine(Folder("a"), "0123456789abcdef.nbt"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(Folder("b"), "0123456789abcdef.nbt"), [4, 5, 6]);
        var removed = new RecentlyRemovedStore(Folder("removed"));
        IReadOnlyList<IMirrorSource> Sources(string folder) =>
            [new DirectoryMirrorSource("Cobblemon/Originals/", folder, removed, keepOwnOnConflict: true)];
        var a = new Pc(() => Sources(Folder("a")));
        var b = new Pc(() => Sources(Folder("b")));

        await SettleAsync(Drive(), tree, a, b);

        Assert.Equal(["Cobblemon/Originals/0123456789abcdef.nbt"], (await Drive().ListTreeAsync(tree)).Select(f => f.Path).Where(p => p.StartsWith("Cobblemon/", StringComparison.Ordinal)));
        Assert.Equal(File.ReadAllBytes(Path.Combine(Folder("a"), "0123456789abcdef.nbt")), File.ReadAllBytes(Path.Combine(Folder("b"), "0123456789abcdef.nbt")));
    }

    private static HomeEntryInfo Entry(ulong tracker, DateTimeOffset seen) =>
        new(tracker, 25, 0, "Pikachu", "Ash", 5, 125, false, 0, (int)tracker, HomeSource.Dump, seen, true, 1, $"hash{tracker}", 9);

    [Fact]
    public async Task The_HOME_dump_reaches_the_other_PC_and_a_forgotten_one_goes_from_both()
    {
        var tree = await Drive().EnsureFolderAsync();
        var homeA = new HomeStore(Folder("a-home"));
        var homeB = new HomeStore(Folder("b-home"));
        var now = DateTimeOffset.UtcNow;
        homeA.Import([(Entry(1, now), [1]), (Entry(2, now), [2])], wholeHome: true);
        var removed = new RecentlyRemovedStore(Folder("removed"));
        IReadOnlyList<IMirrorSource> Sources(HomeStore home) =>
        [
            new DirectoryMirrorSource("HOME/Pokemon/", home.EntriesFolder, removed, keepOwnOnConflict: true),
            new MergingFileMirrorSource("HOME/index.json", home.IndexBytes, HomeStore.IsIndex, home.TakeIndex, home.MergeIndex),
        ];
        var a = new Pc(() => Sources(homeA));
        var b = new Pc(() => Sources(homeB));

        await SettleAsync(Drive(), tree, a, b);
        Assert.Equal([1UL, 2UL], homeB.Entries().Select(e => e.Tracker).Order());
        Assert.Equal(new byte[] { 2 }, homeB.Record(2));

        homeB.Forget(2);
        await SettleAsync(Drive(), tree, b, a);
        Assert.Equal([1UL], homeA.Entries().Select(e => e.Tracker));
        Assert.Null(homeA.Record(2));
    }

    [Fact]
    public async Task Both_PCs_imports_of_HOME_merge_by_who_saw_each_one_last()
    {
        var tree = await Drive().EnsureFolderAsync();
        var homeA = new HomeStore(Folder("a-home"));
        var homeB = new HomeStore(Folder("b-home"));
        var then = DateTimeOffset.UtcNow.AddDays(-1);
        homeA.Import([(Entry(1, then), [1]), (Entry(2, DateTimeOffset.UtcNow) with { Level = 50 }, [2])], wholeHome: false);
        homeB.Import([(Entry(2, then), [2]), (Entry(3, then), [3])], wholeHome: false);
        IReadOnlyList<IMirrorSource> Sources(HomeStore home) =>
            [new MergingFileMirrorSource("HOME/index.json", home.IndexBytes, HomeStore.IsIndex, home.TakeIndex, home.MergeIndex)];
        var a = new Pc(() => Sources(homeA));
        var b = new Pc(() => Sources(homeB));

        await SettleAsync(Drive(), tree, a, b);

        Assert.Equal(homeA.IndexBytes(), homeB.IndexBytes());
        Assert.Equal([1UL, 2UL, 3UL], homeB.Entries().Select(e => e.Tracker).Order());
        Assert.Equal(50, homeB.Entries().Single(e => e.Tracker == 2).Level);
    }

    private sealed class Games(Dictionary<string, (string Game, string File, byte[] Bytes, CloudShelfCard Card)> saves) : ICloudSaveHost
    {
        IReadOnlyList<CloudSaveCandidate> ICloudSaveHost.Saves() => [.. saves.Select(p => new CloudSaveCandidate(p.Key, p.Value.Game, p.Value.File, p.Value.Card))];

        public ValueTask<byte[]> ReadAsync(string documentId, CancellationToken cancellationToken) => ValueTask.FromResult(saves[documentId].Bytes);

        public ValueTask<string?> WriteBackAsync(string documentId, byte[] bytes, CancellationToken cancellationToken) => ValueTask.FromResult<string?>(null);
    }

    [Fact]
    public async Task Another_PC_sees_each_save_as_its_own_shelf_shows_it()
    {
        var tree = await Drive().EnsureFolderAsync();
        var games = new Games(new()
        {
            ["C:/emu/hg.sav"] = ("My HeartGold", "hg.sav", [1], new CloudShelfCard("My HeartGold", "Pokémon HeartGold", "HeartGold", "gold", null, 4, "Lyra", "12:34")),
            ["cobblemon:1"] = (CloudSave.CobblemonFolder, "World.cobblemon", [2], new CloudShelfCard("World")),
        });
        var choices = new CloudSaveChoices(Path.Combine(_root, "gaming", "cloud-saves.json"));
        var gaming = new Pc(() => [new GameSavesMirrorSource(games, choices, "Gaming PC")]);
        await gaming.SyncAsync(Drive(), tree);

        var laptop = new CloudSaveLibrary(Drive(), _ => Task.FromResult(tree), Path.Combine(_root, "laptop"), "Laptop");
        var listed = await laptop.ListAsync();
        var heartGold = listed.Single(s => !s.IsCobblemon);
        Assert.Equal(("Pokémon HeartGold", "Lyra", 4), (heartGold.Card?.Game, heartGold.Card?.TrainerName, heartGold.Card?.Generation));
        Assert.Equal("World", listed.Single(s => s.IsCobblemon).Card?.GameLabel);

        // The shelf file is written again only when it changed.
        var shelf = (await Drive().ListTreeAsync(tree)).Single(f => f.Path.EndsWith(CloudShelfCard.FileName, StringComparison.Ordinal));
        await gaming.SyncAsync(Drive(), tree);
        Assert.Equal(shelf.Modified, (await Drive().ListTreeAsync(tree)).Single(f => f.Path == shelf.Path).Modified);
    }
}

/// <summary>Cobblemon worlds through a shared folder: matched by name, and one this PC lacks joins its list.</summary>
public sealed class CobblemonWorldsThroughTheFolderTests : IDisposable
{
    private const string Prefix = "Cobblemon/Saves/";
    private readonly FakeGoogle _google = new();
    private readonly HttpClient _http;

    public CobblemonWorldsThroughTheFolderTests() => _http = new HttpClient(_google);

    public void Dispose() => _http.Dispose();

    private GoogleDriveTreeAccess Folder() => new(_http, (force, _) => Task.FromResult(_google.ValidToken));

    /// <summary>A PC's Cobblemon list: world name to its bytes; a world from the folder joins it.</summary>
    private sealed class Worlds : ICloudSaveHost
    {
        public Dictionary<string, byte[]> ByName { get; } = [];
        public List<string> Written { get; } = [];

        /// <summary>Worlds that came in from the folder (no Minecraft files here).</summary>
        public HashSet<string> Copies { get; } = [];

        /// <summary>Folder names of worlds taken off this PC's list.</summary>
        public HashSet<string> Removed { get; } = [];

        public void Remove(string name)
        {
            ByName.Remove(name);
            Copies.Remove(name);
            Removed.Add($"{name}.cobblemon");
        }

        public IReadOnlyList<CloudSaveCandidate> Saves() => [.. ByName.Keys.Select(name => new CloudSaveCandidate(name, "Cobblemon", $"{name}.cobblemon"))];

        public ValueTask<byte[]> ReadAsync(string documentId, CancellationToken cancellationToken) => ValueTask.FromResult(ByName[documentId]);

        public ValueTask<string?> WriteBackAsync(string documentId, byte[] bytes, CancellationToken cancellationToken)
        {
            ByName[documentId] = bytes;
            Written.Add(documentId);
            return ValueTask.FromResult<string?>(null);
        }

        public ValueTask<string?> AdoptAsync(string path, byte[] bytes, CancellationToken cancellationToken)
        {
            var relative = path[Prefix.Length..];
            if (Removed.Contains(relative)) return ValueTask.FromResult<string?>("taken off this PC's list");
            var name = relative[..^".cobblemon".Length];
            ByName[name] = bytes;
            Copies.Add(name);
            return ValueTask.FromResult<string?>(null);
        }

        public ValueTask<bool> DropAsync(string documentId, CancellationToken cancellationToken)
        {
            if (!Copies.Remove(documentId)) return ValueTask.FromResult(false);
            ByName.Remove(documentId);
            return ValueTask.FromResult(true);
        }

        public ValueTask<bool> TakeIfSameAsync(string documentId, byte[] theirs, CancellationToken cancellationToken)
        {
            if (!PKForge.Engine.Cobblemon.CobblemonPack.SameWorld(ByName[documentId], theirs)) return ValueTask.FromResult(false);
            ByName[documentId] = theirs;
            return ValueTask.FromResult(true);
        }

        public GameSavesMirrorSource Source() => new(this, Prefix, saves => GameSavesMirrorSource.PathsByName(saves, Prefix), AdoptAsync)
        {
            Removed = Removed.Contains,
            Dropped = DropAsync,
        };
    }

    private static async Task<MirrorState> SyncAsync(GoogleDriveTreeAccess folder, string tree, Worlds worlds, MirrorState? state)
    {
        var (report, next) = await FolderMirrorSync.SyncAsync(folder, tree, [worlds.Source()], state, DateTimeOffset.Now);
        Assert.Null(report.Error);
        Assert.Empty(report.LeftAlone);
        Assert.Empty(report.Conflicts);
        return next;
    }

    private static byte[] World(byte[] party, string player, string fileName) => new PKForge.Engine.Cobblemon.CobblemonPack
    {
        Kind = PKForge.Engine.Cobblemon.CobblemonPackKind.Save,
        Players = new Dictionary<string, string> { ["0000"] = player },
        Files = [new(PKForge.Engine.Cobblemon.CobblemonPackFile.Party, fileName, party), new(PKForge.Engine.Cobblemon.CobblemonPackFile.Pc, "pc.dat", [9])],
    }.Write();

    [Fact]
    public async Task One_world_packed_differently_on_two_PCs_is_one_world_with_no_conflict_and_no_back_and_forth()
    {
        var tree = await Folder().EnsureFolderAsync();
        var gaming = new Worlds();
        var laptop = new Worlds();
        // The same Minecraft files; each PC knows the player by another name, and names the file after its own account.
        gaming.ByName["Survival"] = World([1, 2, 3], "Steve", "aaaa.dat");
        laptop.ByName["Survival"] = World([1, 2, 3], "", "bbbb.dat");

        var gamingState = await SyncAsync(Folder(), tree, gaming, null);
        var laptopState = await SyncAsync(Folder(), tree, laptop, null);
        gamingState = await SyncAsync(Folder(), tree, gaming, gamingState);
        Assert.Equal(gaming.ByName["Survival"], laptop.ByName["Survival"]);
        Assert.Empty(gaming.Written);
        Assert.Empty(laptop.Written);

        // A real change still goes across.
        laptop.ByName["Survival"] = World([4, 5, 6], "", "bbbb.dat");
        laptopState = await SyncAsync(Folder(), tree, laptop, laptopState);
        await SyncAsync(Folder(), tree, gaming, gamingState);
        Assert.True(PKForge.Engine.Cobblemon.CobblemonPack.SameWorld(gaming.ByName["Survival"], World([4, 5, 6], "Steve", "aaaa.dat")));
        Assert.Equal(["Survival"], gaming.Written);
        Assert.Single(await Folder().ListTreeAsync(tree), f => f.Path.StartsWith(Prefix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_world_reaches_the_other_PC_and_an_edit_there_comes_back()
    {
        var tree = await Folder().EnsureFolderAsync();
        var gaming = new Worlds();
        gaming.ByName["Survival"] = [1, 1];
        var laptop = new Worlds();

        var gamingState = await SyncAsync(Folder(), tree, gaming, null);
        var laptopState = await SyncAsync(Folder(), tree, laptop, null);
        Assert.Equal(new byte[] { 1, 1 }, laptop.ByName["Survival"]); // joined the laptop's list

        laptop.ByName["Survival"] = [2, 2];
        laptopState = await SyncAsync(Folder(), tree, laptop, laptopState);
        gamingState = await SyncAsync(Folder(), tree, gaming, gamingState);
        Assert.Equal(new byte[] { 2, 2 }, gaming.ByName["Survival"]);
        Assert.Equal(["Survival"], gaming.Written);

        // Settled: nothing more either way, and one file in the folder.
        await SyncAsync(Folder(), tree, laptop, laptopState);
        await SyncAsync(Folder(), tree, gaming, gamingState);
        Assert.Equal(["Cobblemon/Saves/Survival.cobblemon"], (await Folder().ListTreeAsync(tree)).Select(f => f.Path).Where(p => p.StartsWith(Prefix, StringComparison.Ordinal)));
        Assert.Single(gaming.Written);
    }

    [Fact]
    public async Task A_world_taken_off_a_list_leaves_the_folder_and_the_other_PCs_copy_goes()
    {
        var tree = await Folder().EnsureFolderAsync();
        var gaming = new Worlds();
        gaming.ByName["Survival"] = [1, 1];
        gaming.ByName["Creative"] = [2, 2];
        var laptop = new Worlds();
        var gamingState = await SyncAsync(Folder(), tree, gaming, null);
        var laptopState = await SyncAsync(Folder(), tree, laptop, null);
        Assert.Equal(["Creative", "Survival"], laptop.Copies.Order());

        gaming.Remove("Survival");
        gamingState = await SyncAsync(Folder(), tree, gaming, gamingState);
        Assert.Equal(["Cobblemon/Saves/Creative.cobblemon"], (await Folder().ListTreeAsync(tree)).Select(f => f.Path).Where(p => p.StartsWith(Prefix, StringComparison.Ordinal)));

        // The laptop only had a copy of it: that goes too, and nothing comes back either way.
        laptopState = await SyncAsync(Folder(), tree, laptop, laptopState);
        Assert.False(laptop.ByName.ContainsKey("Survival"));
        await SyncAsync(Folder(), tree, gaming, gamingState);
        await SyncAsync(Folder(), tree, laptop, laptopState);
        Assert.False(gaming.ByName.ContainsKey("Survival"));
        Assert.False(laptop.ByName.ContainsKey("Survival"));
        Assert.Equal(["Cobblemon/Saves/Creative.cobblemon"], (await Folder().ListTreeAsync(tree)).Select(f => f.Path).Where(p => p.StartsWith(Prefix, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_world_taken_off_one_list_stays_while_another_PC_has_its_files()
    {
        var tree = await Folder().EnsureFolderAsync();
        var gaming = new Worlds();
        var laptop = new Worlds();
        gaming.ByName["Survival"] = [1, 1];
        laptop.ByName["Survival"] = [1, 1];
        var gamingState = await SyncAsync(Folder(), tree, gaming, null);
        var laptopState = await SyncAsync(Folder(), tree, laptop, null);

        gaming.Remove("Survival");
        gamingState = await SyncAsync(Folder(), tree, gaming, gamingState);
        laptopState = await SyncAsync(Folder(), tree, laptop, laptopState);
        // The laptop still has it, so it goes back up, but the gaming PC doesn't take it back.
        Assert.Equal(new byte[] { 1, 1 }, laptop.ByName["Survival"]);
        laptopState = await SyncAsync(Folder(), tree, laptop, laptopState);
        var (report, _) = await FolderMirrorSync.SyncAsync(Folder(), tree, [gaming.Source()], gamingState, DateTimeOffset.Now);
        Assert.Null(report.Error);
        Assert.False(gaming.ByName.ContainsKey("Survival"));
    }

    [Fact]
    public async Task A_worlds_players_sit_in_a_folder_named_after_it()
    {
        var tree = await Folder().EnsureFolderAsync();
        var gaming = new Worlds();
        gaming.ByName["My: World/b531aa6c-002f-432c-8d6d-f84ed3d1f66a"] = [1];
        gaming.ByName["My: World/1f2e3d4c-5b6a-4789-8abc-def012345678"] = [2];
        var laptop = new Worlds();

        await SyncAsync(Folder(), tree, gaming, null);
        await SyncAsync(Folder(), tree, laptop, null);

        var paths = (await Folder().ListTreeAsync(tree)).Select(f => f.Path).Where(p => p.StartsWith(Prefix, StringComparison.Ordinal)).Order().ToList();
        Assert.Equal(2, paths.Count);
        Assert.All(paths, p => Assert.Equal(2, p[Prefix.Length..].Split('/').Length));
        Assert.Equal(2, laptop.Copies.Count);
    }
}
