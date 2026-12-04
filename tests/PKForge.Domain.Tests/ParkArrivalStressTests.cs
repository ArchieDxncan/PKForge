using PKForge.Domain;
using Xunit;

namespace PKForge.Domain.Tests;

public sealed class ParkArrivalStressTests
{
    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)]
    public void NewcomersOfEveryKindNeverThrow(int seed)
    {
        var random = new Random(seed);
        int[][] types = [[ParkType.Normal], [ParkType.Water], [ParkType.Fire], [ParkType.Grass], [ParkType.Electric], [ParkType.Ghost],
            [ParkType.Ice], [ParkType.Psychic], [ParkType.Bug], [ParkType.Normal, ParkType.Flying], [ParkType.Rock, ParkType.Ground], [ParkType.Water, ParkType.Flying], [ParkType.Dragon, ParkType.Flying]];
        ParkLifeResident Mon(int i) => new($"r{i}", $"Mon{i}", random.Next(1, 1026), types[random.Next(types.Length)], (ParkPersonality)random.Next(10), random.Next(25));
        var first = Enumerable.Range(0, 30).Select(Mon).ToList();
        var life = new ParkLife(ParkMap.Park, [], seed) { Today = new DateOnly(2026, 10, 6) };
        life.SetResidents(first);
        for (long t = 0; t < 5000; t += 33) life.Advance(t);
        var all = first.Concat(Enumerable.Range(30, 30).Select(Mon)).ToList();
        for (var round = 0; round < 5; round++)
        {
            life.SetResidents(all.Take(30 + round * 6 + 6));
            for (long t = 5000 + round * 60_000; t < 5000 + (round + 1) * 60_000; t += 33) { life.Advance(t); life.TakeMoments(); }
        }
        // Same-species newcomers too.
        life.SetResidents(all.Concat(all.Take(6).Select((m, i) => m with { Id = $"twin{i}" })));
        for (long t = 400_000; t < 500_000; t += 33) { life.Advance(t); life.TakeMoments(); }
    }
}
