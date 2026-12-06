using PKForge.Domain;
using PKForge.Engine.Cobblemon;
using Xunit;

namespace PKForge.Engine.Tests.Cobblemon;

/// <summary>A Cobblemon world on the Transporter list: its players found in the world's pokemon folder, each opened as a save.</summary>
public sealed class CobblemonWorldTests : IDisposable
{
    // Two players whose UUIDs share their first two letters, so their files share a folder.
    private const string Harvey = "b531aa6c-002f-432c-8d6d-f84ed3d1f66a";
    private const string Neighbour = "b5f00d00-1234-4cde-8f00-000000000001";
    private const string Visitor = "1f2e3d4c-5b6a-4789-8abc-def012345678";

    private readonly string _root = Directory.CreateTempSubdirectory("pkforge-cobblemon-world-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string World => Path.Combine(_root, "saves", "My World");

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Cobblemon", "Fixtures", name);

    private string Put(string store, string uuid, string fixture, string? fileName = null)
    {
        var folder = Path.Combine(World, "pokemon", store, uuid[..2]);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, fileName ?? uuid + ".dat");
        File.Copy(Fixture(fixture), path, overwrite: true);
        return path;
    }

    private void Populate()
    {
        Put(CobblemonWorld.PartyStore, Harvey, "harvey-party.dat");
        Put(CobblemonWorld.PcStore, Harvey, "harvey-pc.dat");
        Put(CobblemonWorld.PartyStore, Neighbour, "harvey-party.dat");
        Put(CobblemonWorld.PcStore, Visitor, "harvey-pc.dat");
        // Cobblemon's backups and anything else in the folders are not players.
        Put(CobblemonWorld.PcStore, Harvey, "harvey-pc.dat", Harvey + ".dat.old");
        Put(CobblemonWorld.PcStore, Harvey, "harvey-pc.dat", "notes.dat");
    }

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

    [Fact]
    public void Every_player_is_found_even_when_their_UUIDs_share_a_folder()
    {
        Populate();

        var players = CobblemonWorld.Players(World);

        Assert.Equal([Visitor, Harvey, Neighbour], players.Select(p => p.Uuid));
        var harvey = players.Single(p => p.Uuid == Harvey);
        Assert.EndsWith(Path.Combine("playerpartystore", "b5", Harvey + ".dat"), harvey.PartyPath);
        Assert.EndsWith(Path.Combine("pcstore", "b5", Harvey + ".dat"), harvey.PcPath);
        Assert.Null(players.Single(p => p.Uuid == Neighbour).PcPath);
        Assert.Null(players.Single(p => p.Uuid == Visitor).PartyPath);
    }

    [Fact]
    public void The_world_or_its_pokemon_folder_can_be_picked()
    {
        Populate();

        Assert.True(CobblemonWorld.IsWorld(World));
        Assert.Equal(3, CobblemonWorld.Players(Path.Combine(World, "pokemon")).Count);
        Assert.False(CobblemonWorld.IsWorld(_root));
        Assert.Empty(CobblemonWorld.Players(_root));
    }

    [Fact]
    public void A_world_opens_as_one_save_per_player()
    {
        Populate();
        var store = new CobblemonSaveStore(Path.Combine(_root, "cobblemon-saves.json"));
        var world = store.Add("My World", CobblemonPackKind.World, null, null, World);

        var harvey = store.Get(CobblemonSaveStore.PlayerDocumentId(world, Harvey));

        Assert.NotNull(harvey);
        Assert.Equal(CobblemonPackKind.Save, harvey.Kind);
        Assert.Equal("My World", harvey.Name);
        Assert.NotNull(harvey.PartyPath);
        Assert.NotNull(harvey.PcPath);
        Assert.Equal(Harvey, CobblemonSaveStore.PlayerOf(harvey.Id));
        Assert.Null(CobblemonSaveStore.PlayerOf(world.Id));
        // The world itself is listed once; what opens is its players.
        Assert.Single(store.All);
        Assert.Equal(3, store.Openable().Count);
        Assert.Null(store.Get(CobblemonSaveStore.PlayerDocumentId(world, "00000000-0000-0000-0000-000000000000")));
    }

    [Fact]
    public async Task A_player_reads_and_writes_their_own_files()
    {
        Populate();
        var store = new CobblemonSaveStore(Path.Combine(_root, "cobblemon-saves.json"));
        var world = store.Add("My World", CobblemonPackKind.World, null, null, World);
        var inner = new PathAccess();
        var access = new CobblemonFileAccess(inner, store, null);
        var id = CobblemonSaveStore.PlayerDocumentId(world, Harvey);

        var bytes = (await access.ReadAsync(id)).ToArray();
        var sav = new SAVCobblemon(CobblemonPack.Read(bytes));
        Assert.NotEqual(0, sav.GetPartySlotAtIndex(0).Species);

        // Unchanged: nothing is written.
        await access.WriteAtomicallyAsync(id, sav.Write().ToArray());
        Assert.Empty(inner.Writes);

        // A party Pokémon released: only Harvey's party file changes, not his neighbour's in the same folder.
        var neighbourBefore = File.ReadAllBytes(store.Get(CobblemonSaveStore.PlayerDocumentId(world, Neighbour))!.PartyPath!);
        sav.DeletePartySlot(0);
        await access.WriteAtomicallyAsync(id, sav.Write().ToArray());
        Assert.Equal([store.Get(id)!.PartyPath!], inner.Writes);
        Assert.Equal(neighbourBefore, File.ReadAllBytes(store.Get(CobblemonSaveStore.PlayerDocumentId(world, Neighbour))!.PartyPath!));
    }

    [Fact]
    public async Task Players_are_named_from_the_cache_beside_the_world()
    {
        Populate();
        File.WriteAllText(Path.Combine(_root, "usercache.json"),
            $$"""[{"name":"Harvey","uuid":"{{Harvey}}","expiresOn":"2027-01-01 00:00:00 +0000"}]""");

        var names = await CobblemonWorld.NamesAsync(CobblemonWorld.Players(World), lookup: null);

        Assert.Equal("Harvey", CobblemonWorld.Label(Harvey, names));
        Assert.Equal("1f2e3d4c", CobblemonWorld.Label(Visitor, names));
    }
    [Fact]
    public void Another_PCs_world_is_kept_as_one_world_of_copied_players()
    {
        var store = new CobblemonSaveStore(Path.Combine(_root, "cobblemon-saves.json"));
        var copies = Path.Combine(_root, "copies");

        var world = store.WorldCopy("My World", copies);
        Assert.Same(world, store.WorldCopy("my world", copies));
        Directory.CreateDirectory(world.CopyPath!);
        File.WriteAllBytes(CobblemonSaveStore.CopiedPlayerFile(world.CopyPath!, Harvey), [1]);
        File.WriteAllBytes(CobblemonSaveStore.CopiedPlayerFile(world.CopyPath!, Visitor), [2]);

        var players = store.PlayersOf(world);
        Assert.Equal([Visitor, Harvey], players.Select(p => CobblemonSaveStore.PlayerOf(p.Id)));
        Assert.All(players, p => Assert.NotNull(p.CopyPath));
        Assert.Equal("My World/" + Harvey + ".cobblemon", CobblemonSaveStore.SyncName(players[1]));
        Assert.Equal(2, store.Openable().Count);
        Assert.Null(store.Get(CobblemonSaveStore.PlayerDocumentId(world, "..")));
    }

    [Fact]
    public void Taking_an_entry_off_the_list_remembers_its_folder_names_until_one_is_added_again()
    {
        Populate();
        var path = Path.Combine(_root, "cobblemon-saves.json");
        var store = new CobblemonSaveStore(path);
        var world = store.Add("My World", CobblemonPackKind.World, null, null, World);
        var save = store.Add("Solo", CobblemonPackKind.Save, "party.dat", null, null);

        store.Remove(world.Id);
        store.Remove(save.Id);

        Assert.Empty(store.All);
        // Remembered across restarts.
        var again = new CobblemonSaveStore(path);
        Assert.True(again.WasRemoved($"My World/{Harvey}.cobblemon"));
        Assert.True(again.WasRemoved($"My World/{Visitor}.cobblemon"));
        Assert.True(again.WasRemoved("Solo.cobblemon"));
        Assert.False(again.WasRemoved("Other.cobblemon"));

        again.Add("My World", CobblemonPackKind.World, null, null, World);
        Assert.False(again.WasRemoved($"My World/{Harvey}.cobblemon"));
        Assert.True(again.WasRemoved("Solo.cobblemon"));
    }

    [Fact]
    public void A_renamed_entry_leaves_its_old_name_behind()
    {
        var store = new CobblemonSaveStore(Path.Combine(_root, "cobblemon-saves.json"));
        var save = store.Add("Solo", CobblemonPackKind.Save, "party.dat", null, null);

        store.Update(save with { Name = "Solo run" });

        Assert.True(store.WasRemoved("Solo.cobblemon"));
        Assert.False(store.WasRemoved("Solo run.cobblemon"));
        Assert.Equal("Solo run", store.Get(save.Id)!.Name);
    }
}
