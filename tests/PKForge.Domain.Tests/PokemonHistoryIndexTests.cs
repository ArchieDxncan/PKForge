using Xunit;

namespace PKForge.Domain.Tests;

public class PokemonHistoryIndexTests
{
    private static PokemonHistoryRecord Record(int species, params string[] souls) => PokemonHistoryRecord.Start(souls, species);

    [Fact]
    public void Finds_a_record_by_any_of_its_souls_as_the_store_does()
    {
        var store = new InMemoryPokemonHistoryStore();
        var pikachu = Record(25, "a", "b");
        store.Save(pikachu);
        store.Save(Record(1, "c"));
        var index = new PokemonHistoryIndex(store.All());

        Assert.Equal(store.Find(["b"])!.Souls, index.Find(["b"])!.Souls);
        Assert.Equal(25, index.Find(["x", "a"])!.Species);
        Assert.Null(index.Find(["x"]));
    }

    [Fact]
    public void A_saved_record_replaces_what_was_known_of_its_souls()
    {
        var index = new PokemonHistoryIndex([Record(25, "a")]);

        index.Put(Record(25, "a", "home"));

        Assert.Equal(["a", "home"], index.Find(["home"])!.Souls);
        Assert.Equal(["a", "home"], index.Find(["a"])!.Souls);
    }
}
