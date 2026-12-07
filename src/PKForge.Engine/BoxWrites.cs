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

    internal static void SetStoredBoxSlot(this SaveFile save, PKM pk, int box, int slot, EntityImportSettings settings = default)
    {
        if ((uint)box >= (uint)save.BoxCount || (uint)slot >= (uint)save.BoxSlotCount)
            throw new InvalidOperationException(save is SAV7b && box >= save.BoxCount
                ? NothingIntoPark
                : $"Box/slot {box}/{slot} is outside this save's storage.");
        save.SetBoxSlotAtIndex(pk, box, slot, settings);
    }
}
