using PKHeX.Core;

namespace PKForge.Engine;

/// <summary>
/// Whether two records are one Pokémon: the same HOME tracker when both carry one, else the same
/// identity Pokémon History and the Poképark key it by (PID, encryption constant, OT and trainer ID).
/// A LAN trade from the Transfer Bank uses it to tell the old copy coming back from a different Pokémon.
/// </summary>
public static class TradeIdentity
{
    public static bool Same(byte[] first, string? firstFormat, byte[] second, string? secondFormat)
    {
        if (EntityBytes.Parse(first, firstFormat) is not { Species: > 0 } a) return false;
        if (EntityBytes.Parse(second, secondFormat) is not { Species: > 0 } b) return false;
        if (a is IHomeTrack { Tracker: not 0 } ta && b is IHomeTrack { Tracker: not 0 } tb)
            return ta.Tracker == tb.Tracker;
        return PokemonHistoryService.Soul(a) == PokemonHistoryService.Soul(b);
    }
}
