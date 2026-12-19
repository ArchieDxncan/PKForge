using PKForge.Domain;

namespace PKForge.Engine;

/// <summary>A Pokémon that evolved on arriving in a trade: its new record, and the plan and branch it took (for the scene).</summary>
public sealed record TradeEvolved(byte[] Record, string Format, EvolutionPlan Plan, EvolutionOption Option, string Message);

/// <summary>
/// What the games do when a Pokémon arrives in a trade: Haunter, Kadabra, Machoke and the rest evolve, a held Metal
/// Coat or Dragon Scale is used up evolving Onix or Seadra, Karrablast and Shelmet evolve only when traded for each
/// other, and an Everstone stops it (<see cref="EvolutionService"/> knows each of these).
/// </summary>
public static class TradeEvolution
{
    private const int Karrablast = 588, Shelmet = 616;

    /// <summary>
    /// Evolves <paramref name="record"/> (of <paramref name="format"/>), the Pokémon that came over for
    /// <paramref name="partnerSpecies"/>, as its game would on arriving; null when it doesn't evolve.
    /// <paramref name="receiver"/> is who it arrived with, recorded as its handler when it had none.
    /// </summary>
    public static TradeEvolved? Evolve(ISaveEngine engine, IEvolutionService evolutions, byte[] record, string format,
        int partnerSpecies, string? receiver = null)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(evolutions);
        using var session = engine.OpenEntitySession(record, null, format);
        if (session is null) return null;
        var plan = evolutions.Plan(session, 0, 0, hax: false);
        var option = plan.Options.FirstOrDefault(o => o.IsTrade && o.Available && o.ConditionMet
            && (o.Trigger != EvolutionTrigger.TradeForPartner || partnerSpecies == (plan.Species == Karrablast ? Shelmet : Karrablast)));
        if (option is null) return null;
        var outcome = evolutions.Evolve(session, 0, 0,
            new EvolutionRequest(option.Id, TradePartnerName: string.IsNullOrWhiteSpace(receiver) ? null : receiver, LearnIntoFreeSlots: true));
        if (!outcome.Success) return null;
        var export = session.ExportSlot(0, 0);
        return new TradeEvolved(export.Data, export.Format ?? format, plan, option, outcome.Message);
    }
}
