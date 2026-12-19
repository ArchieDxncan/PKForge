using PKForge.Domain;
using PKForge.Engine;
using PKHeX.Core;
using Xunit;

namespace PKForge.Engine.Tests;

/// <summary>A Pokémon arriving in a trade evolves as its game would: plain trade evolutions, held items used up,
/// Karrablast and Shelmet only for each other, and never with an Everstone.</summary>
public sealed class TradeEvolutionTests
{
    private const ushort Machoke = 67, Machamp = 68, Haunter = 93, Gengar = 94, Onix = 95, Steelix = 208;
    private const ushort Karrablast = 588, Escavalier = 589, Shelmet = 616, Pikachu = 25;
    private const int MetalCoat = 233, Everstone = 229;

    private static readonly SaveEngine Engine = new();
    private static readonly EvolutionService Service = new();

    private sealed class OwnershipSettings : IGenerationOwnershipSettings
    {
        public bool UseCurrentTrainerForGeneration => true;
    }

    private static (byte[] Data, string Format) Record(int generation, ushort species, int level, int heldItem = 0)
    {
        using var session = (SaveEngineSession)Engine.OpenBlankSession(generation);
        session.SetTrainer(new TrainerInfo("Ash", 12345, 54321, 1000, 0));
        var outcome = new LegalizerService(new OwnershipSettings()).Generate(session, 0, 0,
            new GenerationRequest(species, level, Shiny: false, Nature: null, Ability: null, Ball: null, Moves: null));
        Assert.True(outcome.Success, outcome.Message);
        if (heldItem != 0)
        {
            var pk = session.GetEntity(0, 0);
            pk.HeldItem = heldItem;
            session.SaveFile.SetBoxSlotAtIndex(pk, 0, 0, EntityImportSettings.None);
        }
        var export = session.ExportSlot(0, 0);
        return (export.Data, export.Format!);
    }

    private static PKM Read((byte[] Data, string Format) record) =>
        EntityFormat.GetFromBytes(record.Data) ?? throw new InvalidOperationException("unreadable");

    [Theory]
    [InlineData(8, Machoke, Machamp)]
    [InlineData(9, Haunter, Gengar)]
    public void A_trade_evolver_evolves_on_arrival(int generation, ushort from, ushort into)
    {
        var record = Record(generation, from, 40);
        var evolved = TradeEvolution.Evolve(Engine, Service, record.Data, record.Format, Pikachu, "Archie");
        Assert.NotNull(evolved);
        Assert.Equal(into, evolved.Option.Species);
        var pk = Read((evolved.Record, evolved.Format));
        Assert.Equal(into, pk.Species);
        Assert.True(new LegalityAnalysis(pk).Valid, new LegalityAnalysis(pk).Report());
    }

    [Fact]
    public void An_Everstone_stops_it()
    {
        var record = Record(8, Machoke, 40, Everstone);
        Assert.Null(TradeEvolution.Evolve(Engine, Service, record.Data, record.Format, Pikachu));
    }

    [Fact]
    public void A_held_item_evolution_needs_the_item_and_uses_it_up()
    {
        Assert.Null(TradeEvolution.Evolve(Engine, Service, Record(8, Onix, 30).Data, Record(8, Onix, 30).Format, Pikachu));
        var record = Record(8, Onix, 30, MetalCoat);
        var evolved = TradeEvolution.Evolve(Engine, Service, record.Data, record.Format, Pikachu);
        Assert.NotNull(evolved);
        var pk = Read((evolved.Record, evolved.Format));
        Assert.Equal(Steelix, pk.Species);
        Assert.Equal(0, pk.HeldItem);
    }

    [Fact]
    public void Karrablast_evolves_only_when_traded_for_Shelmet()
    {
        var record = Record(8, Karrablast, 30);
        Assert.Null(TradeEvolution.Evolve(Engine, Service, record.Data, record.Format, Pikachu));
        var evolved = TradeEvolution.Evolve(Engine, Service, record.Data, record.Format, Shelmet);
        Assert.NotNull(evolved);
        Assert.Equal(Escavalier, Read((evolved.Record, evolved.Format)).Species);
    }

    [Fact]
    public void Anything_else_arrives_as_it_is()
    {
        var record = Record(9, Pikachu, 20);
        Assert.Null(TradeEvolution.Evolve(Engine, Service, record.Data, record.Format, Machoke));
    }
}
