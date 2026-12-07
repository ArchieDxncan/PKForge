using PKHeX.Core;

namespace PKForge.Engine;

/// <summary>
/// The one way PKForge writes a box spot. PKHeX does not bounds-check a box number: a write past the
/// save's last box lands in whatever block follows. Let's Go shows its GO Park as boxes after its own,
/// so a box number past the save's boxes is a real thing the screen can hand over, and must be refused.
/// </summary>
internal static class BoxWrites
{
    internal const string NothingIntoPark =
        "GO Park only holds Pokémon brought from Pokémon GO. Move a GO Park Pokémon into a box to change it.";

    internal const string PartySpot =
        "That spot holds a party Pokémon: Let's Go keeps the party in the boxes. Change it from the party.";

    internal static void SetStoredBoxSlot(this SaveFile save, PKM pk, int box, int slot, EntityImportSettings settings = default)
    {
        if ((uint)box >= (uint)save.BoxCount || (uint)slot >= (uint)save.BoxSlotCount)
            throw new InvalidOperationException(save is SAV7b && box >= save.BoxCount
                ? NothingIntoPark
                : $"Box/slot {box}/{slot} is outside this save's storage.");
        if (HoldsPartyPokemon(save, box, slot))
            throw new InvalidOperationException(PartySpot);
        save.SetBoxSlotAtIndex(pk, box, slot, settings);
    }

    /// <summary>
    /// Whether a box spot is where Let's Go keeps a party Pokémon. Its party is pointers into the boxes,
    /// so a party Pokémon also sits in a box spot; the game hides it there, and so does PKForge: the spot
    /// reads as empty and takes no writes, so the party is never changed from behind.
    /// </summary>
    internal static bool HoldsPartyPokemon(SaveFile save, int box, int slot)
    {
        if (save is not SAV7b letsGo || (uint)box >= (uint)save.BoxCount) return false;
        var index = box * save.BoxSlotCount + slot;
        for (var i = 0; i < SaveParser.PartySlots(save); i++)
            if (letsGo.GetPartyOffset(i) == letsGo.GetBoxSlotOffset(index)) return true;
        return false;
    }
}
