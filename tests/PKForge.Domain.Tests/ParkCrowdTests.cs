using System.Diagnostics;
using PKForge.Domain;
using Xunit;
using Xunit.Abstractions;

namespace PKForge.Domain.Tests;

/// <summary>A full park (<see cref="ParkLife.MostResidents"/>) stays light to run, and spread out.</summary>
public sealed class ParkCrowdTests(ITestOutputHelper output)
{
    private static List<ParkLifeResident> Full(int seed)
    {
        var random = new Random(seed);
        int[][] types = [[ParkType.Normal], [ParkType.Water], [ParkType.Fire], [ParkType.Grass], [ParkType.Electric], [ParkType.Ghost],
            [ParkType.Ice], [ParkType.Psychic], [ParkType.Bug], [ParkType.Normal, ParkType.Flying], [ParkType.Rock, ParkType.Ground]];
        return [.. Enumerable.Range(0, ParkLife.MostResidents).Select(i => new ParkLifeResident($"r{i}", $"Mon{i}", random.Next(1, 1026),
            types[random.Next(types.Length)], (ParkPersonality)random.Next(10), random.Next(25)))];
    }

    [Fact]
    public void TenMinutesOfAFullParkRunQuickly()
    {
        var life = new ParkLife(ParkMap.Park, Full(3), 3) { Today = new DateOnly(2026, 10, 6) };
        // Warm up (first-use costs), then time ten minutes at the page's 30 steps a second.
        for (long t = 0; t < 10_000; t += 33) { life.Advance(t); life.TakeMoments(); }
        var watch = Stopwatch.StartNew();
        var steps = 0;
        double worst = 0;
        for (long t = 10_000; t < 610_000; t += 33)
        {
            var before = watch.Elapsed.TotalMilliseconds;
            life.Advance(t); life.TakeMoments();
            worst = Math.Max(worst, watch.Elapsed.TotalMilliseconds - before);
            steps++;
        }
        var average = watch.Elapsed.TotalMilliseconds / steps;
        output.WriteLine($"{ParkLife.MostResidents} residents: {average:0.000} ms a step on average, {worst:0.00} ms at worst");
        // A phone has about 16 ms a frame for everything; the life must leave room for drawing.
        Assert.True(average < 2, $"{average:0.000} ms a step on average");
    }

    [Fact]
    public void AFullParkSpreadsOverItsPlaces()
    {
        var life = new ParkLife(ParkMap.Park, Full(5), 5) { Today = new DateOnly(2026, 10, 6) };
        for (long t = 0; t <= 5 * 60 * 1000; t += 200) life.Advance(t);
        var byPlace = life.Actors.Where(a => !ParkLife.IsVisitor(a.Resident.Id))
            .GroupBy(a => ParkMap.Park.RegionAt(a.X, a.Y).Id).ToDictionary(g => g.Key, g => g.Count());
        output.WriteLine(string.Join(", ", byPlace.OrderByDescending(p => p.Value).Select(p => $"{p.Key} {p.Value}")));
        // No single place holds more than half the park.
        Assert.True(byPlace.Values.Max() <= ParkLife.MostResidents / 2, string.Join(", ", byPlace));
    }
}
