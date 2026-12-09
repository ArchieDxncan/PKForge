using PKHeX.Core;

namespace PKForge.Engine;

/// <summary>
/// The one way PKForge reads and writes a box spot. PKHeX does not bounds-check a box number: a write
/// past the save's last box lands in whatever block follows. Let's Go shows its GO Park as boxes after
/// its own, so a box number past the save's boxes is a real thing the screen can hand over, and must be refused.
/// <para>
/// Let's Go has no boxes: it keeps one list of 1,000 Pokémon, and its party is pointers into that
/// list. The game's box shows the list without the party, so PKForge's boxes do too: box spots count
/// along the list skipping the party's places (<see cref="TryStoragePlace"/>). No party Pokémon is in a
/// box, and none leaves a blank spot there; the last spots, as many as the party holds, have no place.
/// </para>
/// </summary>
internal static class BoxWrites
{
    internal const string NothingIntoPark =
        "GO Park only holds Pokémon brought from Pokémon GO. Move a GO Park Pokémon into a box to change it.";

    internal const string NoRoom =
        "Let's Go's storage is full: it holds 1,000 Pokémon with the party.";

    internal static void SetStoredBoxSlot(this SaveFile save, PKM pk, int box, int slot, EntityImportSettings settings = default)
    {
        if ((uint)box >= (uint)save.BoxCount || (uint)slot >= (uint)save.BoxSlotCount)
            throw new InvalidOperationException(save is SAV7b && box >= save.BoxCount
                ? NothingIntoPark
                : $"Box/slot {box}/{slot} is outside this save's storage.");
        if (!TryStoragePlace(save, ref box, ref slot)) throw new InvalidOperationException(NoRoom);
        save.SetBoxSlotAtIndex(pk, box, slot, settings);
    }

    /// <summary>The Pokémon in a box spot as PKForge's boxes show it (for Let's Go, along its list without the party).</summary>
    internal static PKM GetStoredBoxSlot(this SaveFile save, int box, int slot) =>
        TryStoragePlace(save, ref box, ref slot) ? save.GetBoxSlotAtIndex(box, slot) : save.BlankPKM;

    /// <summary>A box spot with no place in Let's Go's list (its last spots, the party's share): empty, taking nothing.</summary>
    internal static bool HasNoPlace(SaveFile save, int box, int slot) => !TryStoragePlace(save, ref box, ref slot);

    /// <summary>
    /// Where a box spot is stored. Every save but Let's Go stores it where it is; Let's Go's spot is the
    /// list place that many places along, not counting the party's. False when that is past the list's end.
    /// </summary>
    internal static bool TryStoragePlace(SaveFile save, ref int box, ref int slot)
    {
        if (save is not SAV7b letsGo || (uint)box >= (uint)save.BoxCount) return true;
        var index = box * save.BoxSlotCount + slot;
        foreach (var party in PartyPlaces(letsGo))
            if (party <= index) index++;
        if (index >= save.BoxCount * save.BoxSlotCount) return false;
        box = index / save.BoxSlotCount;
        slot = index % save.BoxSlotCount;
        return true;
    }

    /// <summary>The list places Let's Go's party Pokémon are stored at, lowest first.</summary>
    private static List<int> PartyPlaces(SAV7b save)
    {
        var first = save.GetBoxSlotOffset(0);
        var places = new List<int>(6);
        for (var i = 0; i < SaveParser.PartySlots(save); i++)
            places.Add((save.GetPartyOffset(i) - first) / save.SIZE_BOXSLOT);
        places.Sort();
        return places;
    }
}
