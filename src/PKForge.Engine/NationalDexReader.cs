using PKForge.Domain;
using PKHeX.Core;

namespace PKForge.Engine;

/// <summary>
/// Reads a parsed save's Pokédex for the National Pokédex during the scan's own parse, so the
/// merge never opens a save a second time: the dex flags, and the Pokémon in its party and boxes
/// (a held Pokémon counts as caught; its form is kept). Read-only. Null when the save cannot be read.
/// </summary>
public static class NationalDexReader
{
    public static SaveDexDigest? FromSave(SaveFile save)
    {
        ArgumentNullException.ThrowIfNull(save);
        try
        {
            var seen = new List<int>();
            var caught = new List<int>();
            var last = Math.Min((int)save.MaxSpeciesID, SaveDexDigest.MaxSpecies);
            for (var species = 1; species <= last; species++)
            {
                var id = (ushort)species;
                if (save.GetSeen(id)) seen.Add(species);
                if (save.GetCaught(id)) caught.Add(species);
            }
            var held = new List<(int, int)>();
            var owned = new List<(int, string)>();
            if (save.HasParty)
                for (var slot = 0; slot < save.PartyCount; slot++) Add(save.GetPartySlotAtIndex(slot));
            if (save.HasBox)
                for (var box = 0; box < save.BoxCount; box++)
                    for (var slot = 0; slot < save.BoxSlotCount; slot++)
                        Add(save.GetBoxSlotAtIndex(box, slot));
            return SaveDexDigest.From(seen, caught, held, owned);

            void Add(PKM pk)
            {
                if (pk.Species is 0 || pk.IsEgg || pk.Species > save.MaxSpeciesID) return;
                held.Add((pk.Species, pk.Form));
                if (TrainerKey(pk) is { } trainer) owned.Add((pk.Species, trainer));
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // A dex that does not read never costs the save its place on the shelf.
            return null;
        }
    }

    /// <summary>A Pokémon's OT: name, trainer ID and secret ID; null for an empty slot, an egg, or no OT name.</summary>
    public static (string Name, int Tid, int Sid)? OriginalTrainer(PKM pk)
    {
        ArgumentNullException.ThrowIfNull(pk);
        if (pk.Species == 0 || pk.IsEgg || string.IsNullOrWhiteSpace(pk.OriginalTrainerName)) return null;
        return (pk.OriginalTrainerName.Trim(), pk.TID16, pk.SID16);
    }

    /// <summary>A Pokémon's OT as the National Pokédex keys it (<see cref="NationalDex.TrainerKey"/>).</summary>
    public static string? TrainerKey(PKM pk) => OriginalTrainer(pk) is { } ot ? NationalDex.TrainerKey(ot.Name, ot.Tid, ot.Sid) : null;

    /// <summary>The OT key of a stored Pokémon's bytes (a Bank entry); null when they do not read.</summary>
    public static string? TrainerKey(byte[] bytes, string? format)
    {
        try { return EntityBytes.Parse(bytes, format) is { } pk ? TrainerKey(pk) : null; }
        catch (Exception error) when (error is not OutOfMemoryException) { return null; }
    }

    /// <summary>A ROM hack's session, read through its own surface (<see cref="SaveDexDigest.Read"/>); null when it cannot be.</summary>
    public static SaveDexDigest? FromSession(ISaveEngineSession session)
    {
        try { return SaveDexDigest.Read(session); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return null; // as above: the save is described all the same
        }
    }
}
