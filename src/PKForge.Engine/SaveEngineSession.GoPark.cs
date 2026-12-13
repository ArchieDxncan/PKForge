using PKForge.Domain;
using PKHeX.Core;

namespace PKForge.Engine;

/// <summary>
/// Let's Go's GO Park: Pokémon brought over from Pokémon GO wait there, in GO's own record
/// (<see cref="GP1"/>), until the player brings them into the game. They show as boxes of their
/// own after the save's boxes, packed in park order: "GO PARK", "GO PARK 2"...
/// They can be looked at, released, or moved out into an empty box spot, which brings them in
/// as the game does (<see cref="GP1.ConvertToPKM(ITrainerInfo)"/>). Nothing can be put into the park.
/// </summary>
public sealed partial class SaveEngineSession
{
    /// <summary>The Pokémon a park record becomes, by park index. PKHeX rolls the PID, nature and
    /// Speed IV afresh on every conversion, so each record is converted once and that Pokémon
    /// is what the box shows, the checks judge, and the move brings in.</summary>
    private readonly Dictionary<int, (byte[] Record, PB7 Pokemon)> _parkPokemon = [];

    /// <summary>Park indices that hold a Pokémon, in park order.</summary>
    private List<int> ParkIndices()
    {
        var indices = new List<int>();
        if (_save is not SAV7b letsGo) return indices;
        for (var index = 0; index < GoParkStorage.Count; index++)
            if (letsGo.Park[index].Species != 0) indices.Add(index);
        return indices;
    }

    /// <summary>How many GO Park boxes a Let's Go save shows (always one, so the park has a place); none elsewhere.</summary>
    private int ParkBoxCount(int occupied) =>
        _save is SAV7b ? Math.Max(1, (occupied + _save.BoxSlotCount - 1) / _save.BoxSlotCount) : 0;

    private int ParkBoxCount() => _save is SAV7b ? ParkBoxCount(ParkIndices().Count) : 0;

    /// <summary>Whether a box number is one of the GO Park boxes.</summary>
    internal bool IsParkBox(int box) =>
        _save is SAV7b && box >= _save.BoxCount && box < _save.BoxCount + ParkBoxCount();

    /// <summary>The park index behind a GO Park box spot, or null for an empty spot.</summary>
    private int? ParkIndexAt(int box, int slot)
    {
        var position = (box - _save.BoxCount) * _save.BoxSlotCount + slot;
        var indices = ParkIndices();
        return position >= 0 && position < indices.Count ? indices[position] : null;
    }

    /// <summary>The Pokémon a GO Park spot holds (a copy), blank for an empty spot.</summary>
    private PKM ParkEntity(int box, int slot) =>
        ParkIndexAt(box, slot) is { } index ? ParkPokemon(index).Clone() : _save.BlankPKM;

    private PB7 ParkPokemon(int index)
    {
        var record = ((SAV7b)_save).Park[index].Data.ToArray();
        if (_parkPokemon.TryGetValue(index, out var known) && known.Record.AsSpan().SequenceEqual(record))
            return known.Pokemon;
        var pokemon = GP1.FromData(record).ConvertToPKM(_save);
        _parkPokemon[index] = (record, pokemon);
        return pokemon;
    }

    /// <summary>What GO sent with the Pokémon in a GO Park spot (its CP and GO trainer); null off the park.</summary>
    public GoParkInfo? GoParkInfoAt(int box, int slot)
    {
        if (!IsParkBox(box) || ParkIndexAt(box, slot) is not { } index) return null;
        var record = ((SAV7b)_save).Park[index];
        var data = record.Data;
        var trainer = GoText(data[..0x10]);
        if (trainer.Length == 0) trainer = GoText(data.Slice(0x10, 0x10));
        var city = GoText(data.Slice(0x7C, 0x60));
        var caughtOn = record.Year > 0 && record.Month is >= 1 and <= 12 && record.Day is >= 1 and <= 31
            ? $"{record.Day:00}/{record.Month:00}/{record.Year}"
            : null;
        return new GoParkInfo(record.CP, trainer, city.Length > 0 ? city : null, caughtOn);
    }

    /// <summary>A GO text field: ASCII as GO writes it, read as UTF-16 when it is laid out that way.</summary>
    private static string GoText(ReadOnlySpan<byte> field)
    {
        if (field.Length >= 2 && field[0] != 0 && field[1] == 0)
        {
            var text = System.Text.Encoding.Unicode.GetString(field[..(field.Length & ~1)]);
            return text.Split('\0')[0].Trim();
        }
        var end = field.IndexOf((byte)0);
        return System.Text.Encoding.ASCII.GetString(end < 0 ? field : field[..end]).Trim();
    }

    /// <summary>Empties a GO Park spot; the park boxes close up behind it.</summary>
    private void ReleaseParkEntity(int box, int slot)
    {
        if (ParkIndexAt(box, slot) is not { } index) return;
        ((SAV7b)_save).Park[index] = new GP1();
        _parkPokemon.Remove(index);
    }

    /// <summary>Brings a GO Park Pokémon into an empty box spot, as the game's GO Park does.
    /// A party spot or an occupied box spot is refused: the park cannot take anything back.</summary>
    private void MoveOutOfPark(int fromBox, int fromSlot, int toBox, int toSlot)
    {
        if (toBox == -1 || IsParkBox(toBox))
            throw new InvalidOperationException(NothingIntoPark);
        if (_save.GetStoredBoxSlot(toBox, toSlot).Species != 0)
            throw new InvalidOperationException("A GO Park Pokémon can only move into an empty box spot.");
        if (ParkIndexAt(fromBox, fromSlot) is not { } index) return;
        _save.SetStoredBoxSlot(ParkPokemon(index).Clone(), toBox, toSlot, ImportReceived);
        ReleaseParkEntity(fromBox, fromSlot);
    }

    private const string NothingIntoPark = BoxWrites.NothingIntoPark;

    private void ThrowIfPark(int box)
    {
        if (IsParkBox(box)) throw new InvalidOperationException(NothingIntoPark);
    }

    /// <summary>The GO Park boxes' spots, for the snapshot.</summary>
    private IEnumerable<SlotSummary> ParkSlots()
    {
        if (_save is not SAV7b) yield break;
        var indices = ParkIndices();
        var boxes = ParkBoxCount(indices.Count);
        for (var position = 0; position < boxes * _save.BoxSlotCount; position++)
        {
            var box = _save.BoxCount + position / _save.BoxSlotCount;
            var slot = position % _save.BoxSlotCount;
            if (position >= indices.Count)
            {
                yield return new SlotSummary(box, slot, null, null, false, true, 0, false, 0, EntitySprite.Traits(_save.BlankPKM));
                continue;
            }
            var entity = ParkPokemon(indices[position]);
            yield return new SlotSummary(box, slot, entity.Species, entity.IsNicknamed ? entity.Nickname : null, entity.IsShiny,
                entity.Valid, entity.Form, false, entity.HeldItem, EntitySprite.Traits(entity));
        }
    }

    private string ParkBoxName(int box)
    {
        var number = box - _save.BoxCount + 1;
        return number == 1 ? "GO PARK" : $"GO PARK {number}";
    }
}
