using System.Net;
using System.Net.Sockets;
using System.Text;
using PKForge.Domain;
using PKForge.Infrastructure;
using Xunit;

namespace PKForge.Domain.Tests;

public sealed class HomeStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pkforge-home-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void ADumpPuttingAPokemonInAnotherBoxKeepsNoStaleSlot()
    {
        var store = new HomeStore(_root);
        // A live read found it in box 3, slot 7.
        store.Import([(Entry(1, "A") with { Box = 2, Slot = 6 }, [1])], wholeHome: false);
        // A dump without positions keeps that place.
        store.Import([(Entry(1, "A"), [1])], wholeHome: false);
        Assert.Equal((2, 6), (store.Entries()[0].Box, store.Entries()[0].Slot));
        // A dump that puts it in box 5 (its folder) does not keep slot 7 of box 3.
        store.Import([(Entry(1, "A") with { Box = 4 }, [1])], wholeHome: false);
        Assert.Equal((4, (int?)null), (store.Entries()[0].Box, store.Entries()[0].Slot));
    }

    [Fact]
    public void ADumpOfAllOfHomeMarksWhatLeftAndAPartOneDoesNot()
    {
        var store = new HomeStore(_root);
        store.Import([(Entry(1, "A"), [1]), (Entry(2, "B"), [2])], wholeHome: true);
        store.Import([(Entry(1, "A"), [1])], wholeHome: false);
        Assert.All(store.Entries(), e => Assert.True(e.InLatestImport));
        store.Import([(Entry(1, "A"), [1])], wholeHome: true);
        Assert.False(store.Entries().Single(e => e.Tracker == 2).InLatestImport);
        // Back in the next dump: in HOME again.
        store.Import([(Entry(1, "A"), [1]), (Entry(2, "B"), [2])], wholeHome: true);
        Assert.True(store.Entries().Single(e => e.Tracker == 2).InLatestImport);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static HomeEntryInfo Entry(ulong tracker, string hash, int? box = null, int? slot = null) =>
        new(tracker, 519, 0, "Pidove", "ARCHIE", 10, 560, false, box, slot, HomeSource.Dump, DateTimeOffset.UtcNow, true, 4, hash, 5);

    [Fact]
    public void AnImportKeepsEachRecordAndCountsWhatChanged()
    {
        var store = new HomeStore(_root);
        Assert.Equal(2, store.Import([(Entry(1, "A"), [1, 2, 3]), (Entry(2, "B"), [4, 5])], wholeHome: true));
        Assert.Equal([1, 2, 3], store.Record(1));
        Assert.Equal(2, store.Entries().Count);

        // The same dump again changes nothing; a changed record is counted and replaced.
        Assert.Equal(0, store.Import([(Entry(1, "A"), [1, 2, 3]), (Entry(2, "B"), [4, 5])], wholeHome: true));
        Assert.Equal(1, store.Import([(Entry(1, "A2"), [9]), (Entry(2, "B"), [4, 5])], wholeHome: true));
        Assert.Equal([9], store.Record(1));
    }

    [Fact]
    public void AWholeImportMarksMissingOnesGoneAndAPartialOneDoesNot()
    {
        var store = new HomeStore(_root);
        store.Import([(Entry(1, "A"), [1]), (Entry(2, "B"), [2])], wholeHome: true);

        store.Import([(Entry(1, "A"), [1])], wholeHome: false);
        Assert.All(store.Entries(), e => Assert.True(e.InLatestImport));

        store.Import([(Entry(1, "A"), [1])], wholeHome: true);
        Assert.False(store.Entries().Single(e => e.Tracker == 2).InLatestImport);
        Assert.NotNull(store.Record(2)); // never deleted by an import
    }

    [Fact]
    public void ADumpWithoutPositionsKeepsTheBoxALiveReadFound()
    {
        var store = new HomeStore(_root);
        store.Import([(Entry(1, "A", box: 4, slot: 7), [1])], wholeHome: false);
        store.Import([(Entry(1, "A"), [1])], wholeHome: false);
        var entry = store.Entries().Single();
        Assert.Equal(4, entry.Box);
        Assert.Equal(7, entry.Slot);
    }

    [Fact]
    public void LinksAreOnePerPokemonPerSaveAndForgettingClearsThem()
    {
        var store = new HomeStore(_root);
        store.Import([(Entry(1, "A"), [1])], wholeHome: true);
        var link = new HomeLink(1, "black.sav", "Black", "soul:1", 0, 3, HomeMatchKind.Copied, DateTimeOffset.UtcNow,
            Baseline: new HomeBaseline(519, 560, [16, 45], [0, 0, 0, 0, 0, 0], "", 70, []));
        store.SaveLink(link);
        store.SaveLink(link with { Slot = 5 });
        Assert.Equal(5, store.Links().Single().Slot);
        Assert.Equal(70, store.Links().Single().Baseline!.Friendship);

        store.Forget(1);
        Assert.Empty(store.Links());
        Assert.Empty(store.Entries());
        Assert.Null(store.Record(1));
    }

    [Fact]
    public async Task TheSwitchClientReadsHomeBoxesOverSysBotbase()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var box = Enumerable.Range(0, HomeOffsets.SlotSize * HomeOffsets.SlotsPerBox).Select(i => (byte)i).ToArray();
        var asked = new List<string>();
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII);
            async Task Answer(string text) => await stream.WriteAsync(Encoding.ASCII.GetBytes(text + "\n"));
            while (await reader.ReadLineAsync() is { } line)
            {
                asked.Add(line);
                if (line == "getVersion") await Answer("2.4");
                else if (line == "getTitleID") await Answer(HomeOffsets.TitleId);
                else if (line == "game version") await Answer("4.1.0");
                else if (line == "getHeapBase") await Answer("0000000100000000");
                else if (line.StartsWith("peekAbsolute ", StringComparison.Ordinal)) await Answer(Convert.ToHexString(box));
            }
        });

        await using (var switchClient = new SysBotbaseClient())
        {
            await switchClient.ConnectAsync("127.0.0.1", port);
            Assert.Equal("4.1.0", switchClient.HomeVersion);
            Assert.Equal(box, await switchClient.ReadBoxAsync(1));
        }
        listener.Stop();
        await server;
        // Box 2 is one box past box 1, which starts at the heap base plus HOME 4.1.0's offset.
        var expected = 0x1_0000_0000UL + 0x715FC0 + (ulong)(HomeOffsets.SlotSize * HomeOffsets.SlotsPerBox);
        Assert.Contains($"peekAbsolute 0x{expected:X16} {HomeOffsets.SlotSize * HomeOffsets.SlotsPerBox}", asked);
        Assert.DoesNotContain(asked, line => line.StartsWith("poke", StringComparison.Ordinal)); // read only
    }

    [Fact]
    public async Task AnUnknownHomeVersionIsRefused()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII);
            while (await reader.ReadLineAsync() is { } line)
            {
                var answer = line switch { "getVersion" => "2.4", "getTitleID" => HomeOffsets.TitleId, "game version" => "9.9.9", _ => "" };
                await stream.WriteAsync(Encoding.ASCII.GetBytes(answer + "\n"));
            }
        });
        await using (var switchClient = new SysBotbaseClient())
        {
            var error = await Assert.ThrowsAsync<NotSupportedException>(() => switchClient.ConnectAsync("127.0.0.1", port));
            Assert.Contains("9.9.9", error.Message, StringComparison.Ordinal);
        }
        listener.Stop();
        await server;
    }
}
