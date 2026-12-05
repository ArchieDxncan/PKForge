using PKForge.Domain;
using PKForge.Engine.Cobblemon;
using PKHeX.Core;
using Xunit;

namespace PKForge.Engine.Tests.Cobblemon;

/// <summary>Home's Cobblemon entries as documents: the files read into one pack and written back out.</summary>
public sealed class CobblemonFileAccessTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pkforge-cobblemon-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Cobblemon", "Fixtures", name);

    private sealed class PathAccess : ISaveFileAccess
    {
        public List<string> Writes { get; } = [];

        public async ValueTask<ReadOnlyMemory<byte>> ReadAsync(string documentId, CancellationToken cancellationToken = default) =>
            await File.ReadAllBytesAsync(documentId, cancellationToken);

        public async ValueTask WriteAtomicallyAsync(string documentId, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
        {
            Writes.Add(documentId);
            await File.WriteAllBytesAsync(documentId, bytes.ToArray(), cancellationToken);
        }
    }

    private sealed class FolderAccess : IFolderFileAccess, IFolderTreeAccess
    {
        public ValueTask<IReadOnlyList<PickedDocument>> ListFilesAsync(string treeId, CancellationToken cancellationToken = default) =>
            new([.. Directory.GetFiles(treeId).Select(f => new PickedDocument(f, Path.GetFileName(f)))]);

        public async ValueTask<ReadOnlyMemory<byte>> ReadFileAsync(string documentId, CancellationToken cancellationToken = default) =>
            await File.ReadAllBytesAsync(documentId, cancellationToken);

        public async ValueTask WriteFileAsync(string treeId, string fileName, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default) =>
            await File.WriteAllBytesAsync(Path.Combine(treeId, fileName), bytes.ToArray(), cancellationToken);

        public ValueTask<IReadOnlyList<FolderEntry>> ListTreeAsync(string treeId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<byte[]> ReadAsync(string treeId, string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask WriteAsync(string treeId, string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<bool> DeleteAsync(string treeId, string path, CancellationToken cancellationToken = default)
        {
            var file = Path.Combine(treeId, path);
            if (!File.Exists(file)) return ValueTask.FromResult(false);
            File.Delete(file);
            return ValueTask.FromResult(true);
        }
    }

    private string Copy(string fixture, string folder)
    {
        var target = Path.Combine(_root, folder);
        Directory.CreateDirectory(target);
        var path = Path.Combine(target, "b531aa6c-002f-432c-8d6d-f84ed3d1f66a.dat");
        File.Copy(Fixture(fixture), path);
        return path;
    }

    [Fact]
    public async Task A_save_entry_reads_both_files_and_writes_only_what_changed()
    {
        var party = Copy("harvey-party.dat", "playerpartystore");
        var pc = Copy("harvey-pc.dat", "pcstore");
        var pcBefore = File.ReadAllBytes(pc);
        var store = new CobblemonSaveStore(Path.Combine(_root, "cobblemon-saves.json"));
        var entry = store.Add("Me and Harvey", CobblemonPackKind.Save, party, pc, null);
        var inner = new PathAccess();
        var access = new CobblemonFileAccess(inner, store, null);

        var sav = await OpenAsync(access, entry);

        // Unchanged: nothing is written to Minecraft's files.
        await access.WriteAtomicallyAsync(entry.DocumentId, sav.Write().ToArray());
        Assert.Empty(inner.Writes);

        // A party Pokémon moves to an empty PC slot: both files change, PC first.
        var mon = sav.GetPartySlotAtIndex(0);
        Assert.NotEqual(0, mon.Species);
        var (box, slot) = FirstEmpty(sav);
        sav.SetBoxSlotAtIndex(mon, box, slot);
        sav.DeletePartySlot(0);
        var original = (await access.ReadAsync(entry.DocumentId)).ToArray();
        var candidate = sav.Write().ToArray();
        // PKForge's write checks let the entry be saved like any game.
        Assert.Null(WriteSafety.AssessLayoutRisk(original));
        Assert.Null(WriteSafety.CheckWriteSafety(original, candidate, null));
        await access.WriteAtomicallyAsync(entry.DocumentId, candidate);
        Assert.Equal([pc, party], inner.Writes);
        Assert.NotEqual(pcBefore, File.ReadAllBytes(pc));

        // And it reads back where it went.
        var again = await OpenAsync(access, entry);
        var moved = again.GetBoxSlotAtIndex(box, slot);
        Assert.Equal(mon.EncryptionConstant, moved.EncryptionConstant);
        Assert.Equal(mon.Species, moved.Species);
    }

    private sealed class FakeMojang : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("{\"id\":\"x\",\"name\":\"Harvey\"}"),
            });
        }
    }

    [Fact]
    public async Task A_player_trainer_is_named_from_Mojang_once_and_then_from_the_cache()
    {
        var pc = Copy("harvey-pc.dat", "pcstore");
        var store = new CobblemonSaveStore(Path.Combine(_root, "cobblemon-saves.json"));
        var entry = store.Add("Me and Harvey", CobblemonPackKind.Save, null, pc, null);
        var mojang = new FakeMojang();
        var cache = Path.Combine(_root, "players.json");
        var access = new CobblemonFileAccess(new PathAccess(), store, null, new CobblemonPlayerNames(cache, new HttpClient(mojang)));

        var sav = await OpenAsync(access, entry);
        var names = Enumerable.Range(0, sav.BoxCount).SelectMany(b => sav.GetBoxData(b)).Where(p => p.Species != 0).Select(p => p.OriginalTrainerName).ToList();
        Assert.Contains("Harvey", names);
        Assert.DoesNotContain("Trainer", names);
        Assert.True(mojang.Calls > 0);

        // Offline now: the names come from PKForge's own cache.
        var offline = new FakeMojang();
        var again = new CobblemonFileAccess(new PathAccess(), store, null, new CobblemonPlayerNames(cache, new HttpClient(offline)));
        await OpenAsync(again, entry);
        Assert.Equal(0, offline.Calls);
    }

    [Fact]
    public void The_list_is_kept_between_launches()
    {
        var path = Path.Combine(_root, "cobblemon-saves.json");
        var store = new CobblemonSaveStore(path);
        var entry = store.Add("Server", CobblemonPackKind.Save, null, "pc.dat", null);
        store.Update(entry with { Name = "2nd Server", Boxes = 60 });
        var reopened = new CobblemonSaveStore(path).Get(entry.DocumentId);
        Assert.NotNull(reopened);
        Assert.Equal("2nd Server", reopened.Name);
        Assert.Equal(60, reopened.Boxes);
        Assert.Equal("pc.dat", reopened.PcPath);
    }

    [Fact]
    public async Task A_legacy_folder_writes_its_changes_and_drops_the_files_of_Pokemon_that_left()
    {
        var folder = Path.Combine(_root, "json");
        Directory.CreateDirectory(folder);
        foreach (var file in Directory.GetFiles(Fixture("json"))) File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
        var before = Directory.GetFiles(folder).ToDictionary(f => Path.GetFileName(f), File.ReadAllBytes);
        var store = new CobblemonSaveStore(Path.Combine(_root, "cobblemon-saves.json"));
        var entry = store.Add("Transporter 1", CobblemonPackKind.Legacy, null, null, folder);
        var access = new CobblemonFileAccess(new PathAccess(), store, new FolderAccess());

        var sav = await OpenAsync(access, entry);
        await access.WriteAtomicallyAsync(entry.DocumentId, sav.Write().ToArray());
        foreach (var (name, bytes) in before) Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(folder, name)));

        // One Pokémon leaves the folder (to a game): its file goes, the rest stay as they were.
        var (box, slot) = FirstFull(sav);
        sav.SetBoxSlotAtIndex(sav.BlankPKM, box, slot);
        await access.WriteAtomicallyAsync(entry.DocumentId, sav.Write().ToArray());
        Assert.Equal(before.Count - 1, Directory.GetFiles(folder).Length);
        foreach (var file in Directory.GetFiles(folder)) Assert.Equal(before[Path.GetFileName(file)], File.ReadAllBytes(file));
    }

    private static async Task<SAVCobblemon> OpenAsync(ISaveFileAccess access, CobblemonEntry entry) =>
        new(CobblemonPack.Read((await access.ReadAsync(entry.DocumentId)).Span));

    private static (int Box, int Slot) FirstEmpty(SaveFile sav)
    {
        for (var box = 0; box < sav.BoxCount; box++)
        for (var slot = 0; slot < sav.BoxSlotCount; slot++)
            if (sav.GetBoxSlotAtIndex(box, slot).Species == 0) return (box, slot);
        throw new InvalidOperationException("No empty slot.");
    }

    private static (int Box, int Slot) FirstFull(SaveFile sav)
    {
        for (var box = 0; box < sav.BoxCount; box++)
        for (var slot = 0; slot < sav.BoxSlotCount; slot++)
            if (sav.GetBoxSlotAtIndex(box, slot).Species != 0) return (box, slot);
        throw new InvalidOperationException("No Pokémon.");
    }

    [Fact]
    public async Task A_world_kept_as_PKForges_own_copy_reads_and_writes_that_file()
    {
        var store = new CobblemonSaveStore(Path.Combine(_root, "cobblemon-saves.json"));
        var copy = Path.Combine(_root, "copies", "world.cobblemon");
        var first = new CobblemonPack { Kind = CobblemonPackKind.Save, Files = [new CobblemonPackFile(CobblemonPackFile.Party, "party.dat", [1, 2])] }.Write();
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.WriteAllBytes(copy, first);
        var entry = store.AddCopy("World", CobblemonPackKind.Save, copy, 0);
        var access = new CobblemonFileAccess(new PathAccess(), store, null);

        Assert.Equal(first, (await access.ReadAsync(entry.DocumentId)).ToArray());
        var edited = new CobblemonPack { Kind = CobblemonPackKind.Save, Files = [new CobblemonPackFile(CobblemonPackFile.Party, "party.dat", [3, 4])] }.Write();
        await access.WriteAtomicallyAsync(entry.DocumentId, edited);
        Assert.Equal(edited, File.ReadAllBytes(copy));
        Assert.Equal(copy, new CobblemonSaveStore(Path.Combine(_root, "cobblemon-saves.json")).Get(entry.Id)?.CopyPath);
    }

    private static byte[] Pack(CobblemonPackKind kind, string player, params (string Role, string Name, byte[] Bytes)[] files) => new CobblemonPack
    {
        Kind = kind,
        Players = new Dictionary<string, string> { ["0000"] = player },
        Files = [.. files.Select(f => new CobblemonPackFile(f.Role, f.Name, f.Bytes))],
    }.Write();

    [Fact]
    public void Two_packs_are_the_same_world_when_their_Minecraft_files_are()
    {
        var save = Pack(CobblemonPackKind.Save, "Steve", (CobblemonPackFile.Party, "a.dat", [1]), (CobblemonPackFile.Pc, "a.dat", [2]));
        Assert.True(CobblemonPack.SameWorld(save, Pack(CobblemonPackKind.Save, "", (CobblemonPackFile.Pc, "b.dat", [2]), (CobblemonPackFile.Party, "b.dat", [1]))));
        Assert.False(CobblemonPack.SameWorld(save, Pack(CobblemonPackKind.Save, "Steve", (CobblemonPackFile.Party, "a.dat", [1]), (CobblemonPackFile.Pc, "a.dat", [3]))));
        Assert.False(CobblemonPack.SameWorld(save, Pack(CobblemonPackKind.Save, "Steve", (CobblemonPackFile.Party, "a.dat", [1]))));
        // A legacy folder's files count by name.
        var legacy = Pack(CobblemonPackKind.Legacy, "", (CobblemonPackFile.Mon, "1.json", [1]), (CobblemonPackFile.Mon, "2.json", [2]));
        Assert.True(CobblemonPack.SameWorld(legacy, Pack(CobblemonPackKind.Legacy, "x", (CobblemonPackFile.Mon, "2.json", [2]), (CobblemonPackFile.Mon, "1.json", [1]))));
        Assert.False(CobblemonPack.SameWorld(legacy, Pack(CobblemonPackKind.Legacy, "", (CobblemonPackFile.Mon, "1.json", [2]), (CobblemonPackFile.Mon, "2.json", [1]))));
        Assert.False(CobblemonPack.SameWorld(save, [1, 2, 3]));
    }
}
