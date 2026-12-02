using PKForge.Domain;
using Xunit;

namespace PKForge.Domain.Tests;

/// <summary>A Pokémon invited while the park is running walks in through a gate.</summary>
public sealed class ParkArrivalTests
{
    private static ParkLifeResident Mon(string id, int species, params int[] types) =>
        new(id, id, species, types, ParkPersonality.Playful, 0);

    [Fact]
    public void AtTheStartEveryoneIsAlreadyThere_ButANewcomerWalksIn()
    {
        var pikachu = Mon("pikachu", 25, ParkType.Electric);
        var life = new ParkLife(ParkMap.Park, [pikachu], seed: 4) { Today = new DateOnly(2026, 10, 6) };
        life.Advance(1000);
        var gates = ParkMap.Park.Spots.Where(s => s.Kind == ParkSpotKind.Gate).ToArray();

        var eevee = Mon("eevee", 133, ParkType.Normal);
        life.SetResidents([pikachu, eevee]);

        var newcomer = life["eevee"]!;
        Assert.Contains(gates, g => g.X == newcomer.X && g.Y == newcomer.Y);
        // It is a resident: it does not leave again.
        for (long t = 1000; t < 900_000; t += 33) life.Advance(t);
        Assert.NotNull(life["eevee"]);
        Assert.DoesNotContain(gates, g => g.X == life["eevee"]!.X && g.Y == life["eevee"]!.Y);
    }

    [Fact]
    public void OneOfItsKindComesToGreetIt()
    {
        var first = Mon("eevee-1", 133, ParkType.Normal);
        var life = new ParkLife(ParkMap.Park, [first], seed: 9) { Today = new DateOnly(2026, 10, 6) };
        life.Advance(1000);
        life.SetResidents([first, Mon("eevee-2", 133, ParkType.Normal)]);
        life.Advance(1300);
        Assert.StartsWith("Welcoming", life["eevee-1"]!.Activity);
    }

    [Fact]
    public void AWholeNewRosterDoesNotQueueAtTheGates()
    {
        var life = new ParkLife(ParkMap.Park, [], seed: 5) { Today = new DateOnly(2026, 10, 6) };
        life.Advance(1000);
        var gates = ParkMap.Park.Spots.Where(s => s.Kind == ParkSpotKind.Gate).ToArray();
        life.SetResidents(Enumerable.Range(0, 20).Select(i => Mon($"r{i}", 25 + i, ParkType.Normal)));
        var atGates = life.Actors.Count(a => gates.Any(g => g.X == a.X && g.Y == a.Y));
        Assert.InRange(atGates, 1, ParkLife.MostWalkingIn);
        Assert.Equal(20, life.Actors.Count);
    }
}
