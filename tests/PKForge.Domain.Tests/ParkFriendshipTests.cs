using PKForge.Domain;
using Xunit;

namespace PKForge.Domain.Tests;

/// <summary>Friendship earned in the Poképark, waiting to go back to the real Pokémon.</summary>
public sealed class ParkFriendshipTests
{
    private static readonly DateOnly Monday = new(2026, 12, 7);

    [Fact]
    public void ThingsDoneTogetherAddUp()
    {
        var ledger = ParkFriendship.Earn(ParkFriendshipLedger.Empty, "pikachu", ParkDeed.Pat, Monday);
        ledger = ParkFriendship.Earn(ledger, "pikachu", ParkDeed.LovedBerry, Monday);
        ledger = ParkFriendship.Earn(ledger, "eevee", ParkDeed.Talked, Monday);

        Assert.Equal(5, ledger.PendingFor("pikachu"));
        Assert.Equal(1, ledger.PendingFor("eevee"));
    }

    [Fact]
    public void ADayIsCappedAndTheNextDayStartsAgain()
    {
        var ledger = ParkFriendshipLedger.Empty;
        for (var i = 0; i < 50; i++) ledger = ParkFriendship.Earn(ledger, "pikachu", ParkDeed.Pat, Monday);
        Assert.Equal(ParkFriendship.DailyCap, ledger.PendingFor("pikachu"));

        ledger = ParkFriendship.Earn(ledger, "pikachu", ParkDeed.Pat, Monday.AddDays(1));
        Assert.Equal(ParkFriendship.DailyCap + 2, ledger.PendingFor("pikachu"));
    }

    [Fact]
    public void NeverMoreWaitsThanAFriendshipCanHold()
    {
        var ledger = ParkFriendshipLedger.Empty;
        for (var day = 0; day < 40; day++)
        for (var i = 0; i < 20; i++)
            ledger = ParkFriendship.Earn(ledger, "pikachu", ParkDeed.Brushed, Monday.AddDays(day));
        Assert.Equal(ParkFriendship.MostPending, ledger.PendingFor("pikachu"));
    }

    [Fact]
    public void SettlingClearsOnlyThatPokemon()
    {
        var ledger = ParkFriendship.Earn(ParkFriendshipLedger.Empty, "pikachu", ParkDeed.Pat, Monday);
        ledger = ParkFriendship.Earn(ledger, "eevee", ParkDeed.Pat, Monday);

        ledger = ParkFriendship.Settled(ledger, "pikachu");

        Assert.Equal(0, ledger.PendingFor("pikachu"));
        Assert.Equal(2, ledger.PendingFor("eevee"));
        // Settling does not give back today's allowance.
        for (var i = 0; i < 20; i++) ledger = ParkFriendship.Earn(ledger, "pikachu", ParkDeed.Pat, Monday);
        Assert.Equal(ParkFriendship.DailyCap - 2, ledger.PendingFor("pikachu"));
    }

    [Fact]
    public void ItSurvivesSavingAndLoading()
    {
        var ledger = ParkFriendship.Earn(ParkFriendshipLedger.Empty, "pikachu", ParkDeed.Fetch, Monday);
        var back = ParkFriendship.Load(ParkFriendship.Save(ledger));

        Assert.Equal(Monday, back.Day);
        Assert.Equal(2, back.PendingFor("pikachu"));
        Assert.Same(ParkFriendshipLedger.Empty, ParkFriendship.Load("not json"));
        Assert.Same(ParkFriendshipLedger.Empty, ParkFriendship.Load(null));
    }
}
