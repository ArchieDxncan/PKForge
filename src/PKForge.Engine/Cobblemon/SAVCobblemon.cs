using System.Security.Cryptography;
using System.Text;
using PKHeX.Core;

namespace PKForge.Engine.Cobblemon;

/// <summary>
/// A Cobblemon entry as a game: its party (six) and its PC boxes of 30, every Pokémon as a PK9, so
/// it opens, edits and trades like any Scarlet/Violet save. Written back, each Pokémon still as it
/// was is its own compound byte for byte; a changed or new one is its compound (from the slot, or the
/// one kept when it left Cobblemon) with the games' data laid over it. Everything else in the files
/// (wallpapers, the backup store, other mods' keys) is left as it was.
/// </summary>
public sealed class SAVCobblemon : SaveFile, IBoxDetailName
{
    private const int PartySlots = 6;
    private const int BoxSlots = 30;
    private const int DefaultBoxes = 40;
    private const int SizeStored = 0x148; // PK9, as Scarlet/Violet stores it
    private const int SizeParty = 0x158;

    /// <summary>Scarlet/Violet's limits (items, moves, species), from a blank save of it.</summary>
    private static readonly SAV9SV Limits = new();

    private static PK9 Decrypted(byte[] encrypted)
    {
        var copy = encrypted.AsSpan(0, SizeStored).ToArray();
        PokeCrypto.Decrypt8(copy);
        return new PK9(copy);
    }

    private readonly CobblemonPack _pack;
    private readonly Layout _layout;
    private readonly NbtCompound?[] _source;
    private readonly byte[]?[] _loaded;
    private readonly string?[] _fileNames;
    private readonly int[] _partyNames = [-1, -1, -1, -1, -1, -1];
    private readonly List<(int Box, int Slot, NbtCompound Mon)> _unreadable = [];

    /// <summary>The boxes the player named in Cobblemon's PC (its <c>BoxName</c>); a box not in it is "Box N".</summary>
    private readonly Dictionary<int, string> _boxNames = [];

    /// <summary>How the entry's files sit: kept from the read for the write.</summary>
    private sealed record Layout(
        CobblemonPackKind Kind, int Boxes, bool HasPartyFile, bool HasPcFile,
        NbtCompound? Party, bool PartyGzip, string PartyRoot,
        NbtCompound? Pc, bool PcGzip, string PcRoot, int DataVersion, string Player);

    public SAVCobblemon(CobblemonPack pack) : this(pack, Read(pack)) { }

    private SAVCobblemon(CobblemonPack pack, Layout layout)
        : base(new byte[(PartySlots * SizeParty) + (layout.Boxes * BoxSlots * SizeStored)])
    {
        _pack = pack;
        _layout = layout;
        var count = PartySlots + (layout.Boxes * BoxSlots);
        _source = new NbtCompound?[count];
        _loaded = new byte[]?[count];
        _fileNames = new string?[count];
        Party = layout.HasPartyFile ? 0 : -1;
        Names = new CobblemonNames(pack.Players);

        var player = Names.Player(layout.Player);
        OT = player is { Length: > 0 } ? (player.Length > 12 ? player[..12] : player) : "Trainer";
        var id = SHA256.HashData(Encoding.UTF8.GetBytes(layout.Player.ToLowerInvariant()));
        TID16 = BitConverter.ToUInt16(id, 0);
        SID16 = BitConverter.ToUInt16(id, 2);

        if (layout.Kind == CobblemonPackKind.Legacy) LoadLegacy();
        else LoadSave();
    }

    /// <summary>Players' names, for the Pokémon's trainers.</summary>
    public CobblemonNames Names { get; }

    /// <summary>What the entry reads: Cobblemon's own files, or a Transporter 1 folder.</summary>
    public CobblemonPackKind Kind => _layout.Kind;

    // ---- Reading -----------------------------------------------------------------------------

    private static Layout Read(CobblemonPack pack)
    {
        if (pack.Kind == CobblemonPackKind.Legacy)
        {
            var mons = pack.Files.Where(f => f.Role == CobblemonPackFile.Mon).Select(f => CobblemonLegacyJson.Read(f.Bytes)).OfType<CobblemonLegacyJson.LegacyMon>().ToList();
            var needed = Math.Max(mons.Count == 0 ? 0 : mons.Max(m => m.Box) + 1, (mons.Count + BoxSlots - 1) / BoxSlots);
            var legacyBoxes = Math.Clamp(Math.Max(pack.Boxes, Math.Max(needed, DefaultBoxes)), 1, 500);
            return new Layout(CobblemonPackKind.Legacy, legacyBoxes, false, false, null, false, "", null, false, "", 2, "");
        }

        NbtCompound? party = null, pc = null;
        bool partyGzip = true, pcGzip = true;
        string partyRoot = "", pcRoot = "";
        string player = "";
        if (pack.File(CobblemonPackFile.Party) is { } partyFile)
        {
            party = Nbt.Read(partyFile.Bytes, out partyGzip, out partyRoot);
            player = Path.GetFileNameWithoutExtension(partyFile.Name);
        }
        if (pack.File(CobblemonPackFile.Pc) is { } pcFile)
        {
            pc = Nbt.Read(pcFile.Bytes, out pcGzip, out pcRoot);
            if (player.Length == 0) player = Path.GetFileNameWithoutExtension(pcFile.Name);
        }
        if (party is null && pc is null) throw new InvalidDataException("This Cobblemon save has neither a party file nor a PC file.");

        var boxes = 0;
        if (pc is not null)
        {
            var inFile = pc.Names.Select(n => n.StartsWith("Box", StringComparison.Ordinal) && int.TryParse(n.AsSpan(3), out var b) ? b + 1 : 0).DefaultIfEmpty(0).Max();
            boxes = Math.Clamp(Math.Max(Math.Max(pc.GetInt("BoxCount", DefaultBoxes), inFile), Math.Max(pack.Boxes, 1)), 1, 500);
        }
        var version = new[] { party, pc }.OfType<NbtCompound>().SelectMany(AllMons).Select(m => m.GetInt("cobblemon:data_version", 1)).DefaultIfEmpty(2).Max();
        return new Layout(CobblemonPackKind.Save, boxes, party is not null, pc is not null, party, partyGzip, partyRoot, pc, pcGzip, pcRoot, version, player);
    }

    private static IEnumerable<NbtCompound> AllMons(NbtCompound root)
    {
        foreach (var (name, tag) in root.Entries)
        {
            if (tag is not NbtCompound compound) continue;
            if (name.StartsWith("Slot", StringComparison.Ordinal) && compound.Has("Species")) yield return compound;
            else if (name.StartsWith("Box", StringComparison.Ordinal))
                foreach (var (slot, mon) in compound.Entries)
                    if (slot.StartsWith("Slot", StringComparison.Ordinal) && mon is NbtCompound m && m.Has("Species")) yield return m;
        }
    }

    private void LoadSave()
    {
        if (_layout.Party is { } party)
        {
            var at = 0;
            foreach (var (index, mon) in Slots(party).OrderBy(s => s.Index))
            {
                if (at < PartySlots && Place(-1, at, mon)) _partyNames[at++] = index;
                else _unreadable.Add((-1, -1, mon));
            }
            PartyCount = at;
        }
        if (_layout.Pc is { } pc)
        {
            for (var box = 0; box < _layout.Boxes; box++)
            {
                if (pc.GetCompound($"Box{box}") is not { } compound) continue;
                if (compound.GetString(BoxNameKey) is { Length: > 0 } name) _boxNames[box] = name;
                foreach (var (slot, mon) in Slots(compound))
                {
                    if (slot >= BoxSlots || !Place(box, slot, mon)) _unreadable.Add((box, slot, mon));
                }
            }
        }
    }

    private void LoadLegacy()
    {
        var mons = _pack.Files.Where(f => f.Role == CobblemonPackFile.Mon)
            .Select(f => (File: f, Mon: CobblemonLegacyJson.Read(f.Bytes))).ToList();
        var waiting = new List<(CobblemonPackFile File, CobblemonLegacyJson.LegacyMon Mon)>();
        foreach (var (file, mon) in mons)
        {
            if (mon is null) continue; // not a Pokémon file: written back untouched
            if (mon.Box >= 0 && mon.Box < _layout.Boxes && mon.Slot is >= 0 and < BoxSlots && _source[Index(mon.Box, mon.Slot)] is null
                && Place(mon.Box, mon.Slot, mon.Mon))
                _fileNames[Index(mon.Box, mon.Slot)] = file.Name;
            else waiting.Add((file, mon));
        }
        // Files without a place (or two in one place) fill the first empty slots.
        foreach (var (file, mon) in waiting)
        {
            var free = Enumerable.Range(PartySlots, _source.Length - PartySlots).FirstOrDefault(i => _source[i] is null, -1);
            if (free < 0) break;
            var (box, slot) = ((free - PartySlots) / BoxSlots, (free - PartySlots) % BoxSlots);
            if (Place(box, slot, mon.Mon)) _fileNames[free] = file.Name;
        }
    }

    private static IEnumerable<(int Index, NbtCompound Mon)> Slots(NbtCompound holder)
    {
        foreach (var (name, tag) in holder.Entries)
            if (name.StartsWith("Slot", StringComparison.Ordinal) && int.TryParse(name.AsSpan(4), out var index) && tag is NbtCompound mon && mon.Has("Species"))
                yield return (index, mon);
    }

    private bool Place(int box, int slot, NbtCompound mon)
    {
        PKM? converted;
        try { converted = CobblemonConverter.ToPkm(mon, Names); }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or IndexOutOfRangeException or FormatException) { converted = null; }
        if (converted is null) return false;
        var pk = converted as PK9 ?? EntityConverter.ConvertToType(converted, typeof(PK9), out _) as PK9 ?? Carried(converted);
        if (pk is null) return false;

        var index = Index(box, slot);
        var span = SlotSpan(box, slot);
        if (box == -1) pk.WriteEncryptedDataParty(span);
        else pk.WriteEncryptedDataStored(span);
        _source[index] = mon;
        _loaded[index] = span.ToArray();
        CobblemonOriginals.Store.Keep(pk.EncryptionConstant, pk.PID, mon);
        return true;
    }

    /// <summary>
    /// A Legends Pokémon of a species Scarlet/Violet lacks (a Legends: Arceus Crobat, Chatot or Wormadam), which
    /// PKHeX will not convert: held as a PK9 all the same, its fields copied across, since Cobblemon is not
    /// Scarlet/Violet and has every species. It leaves as Cobblemon keeps it, never as this copy.
    /// </summary>
    private static PK9? Carried(PKM legends)
    {
        var pk = new PK9();
        legends.TransferPropertiesWithReflection(pk);
        if (pk.Species != legends.Species || pk.Form != legends.Form) return null;
        pk.ResetPartyStats();
        pk.RefreshChecksum();
        return pk;
    }

    private static int Index(int box, int slot) => box == -1 ? slot : PartySlots + (box * BoxSlots) + slot;

    private Span<byte> SlotSpan(int box, int slot) => box == -1
        ? Data.Slice(GetPartyOffset(slot), SIZE_PARTY)
        : Data.Slice(GetBoxOffset(box) + (slot * SIZE_STORED), SIZE_STORED);

    // ---- Writing -----------------------------------------------------------------------------

    protected override Memory<byte> GetFinalData() =>
        (_layout.Kind == CobblemonPackKind.Legacy ? WriteLegacy() : WriteSave()).Write();

    /// <summary>The Pokémon in a slot as Cobblemon saves it; null when the slot is empty.</summary>
    private (NbtCompound Mon, PKM Pk)? Compound(int box, int slot)
    {
        var index = Index(box, slot);
        var span = SlotSpan(box, slot);
        if (span.IndexOfAnyExcept((byte)0) < 0) return null;
        var pk = box == -1 ? GetPartySlotAtIndex(slot) : GetBoxSlotAtIndex(box, slot);
        if (pk.Species == 0) return null;
        // As it was read: the compound itself, untouched.
        if (_loaded[index] is { } loaded && _source[index] is { } source && span.SequenceEqual(loaded))
            return (source, pk);
        var (template, arrived) = Template(index, pk);
        // Arrived in this slot (from a game, or another slot): where it came from is as Cobblemon kept it (see KeepOrigin).
        if (arrived && template is not null) CobblemonConverter.KeepOrigin(pk, template, Names);
        var mon = CobblemonConverter.ToCobblemon(pk, template, _layout.DataVersion);
        CobblemonOriginals.Store.Keep(pk.EncryptionConstant, pk.PID, mon);
        return (mon, pk);
    }

    /// <summary>
    /// A Pokémon was brought into this slot from outside: what the slot was read with is no longer its own.
    /// One coming back to the slot it left is a Pokémon back from a game, not the one read here, so it
    /// starts from the compound kept when it left (and keeps its origin), never this slot's old copy. The
    /// slot then holds it as Cobblemon will save it, as it would read once the save is opened again:
    /// from Cobblemon, not from the game it visited.
    /// </summary>
    internal void Arrived(int box, int slot)
    {
        var index = Index(box, slot);
        _source[index] = null;
        _loaded[index] = null;
        if (Compound(box, slot) is { } arrived) Place(box, slot, arrived.Mon);
    }

    /// <summary>The Pokémon in a slot as Cobblemon would save it now, or null when the slot is empty.</summary>
    public NbtCompound? CobblemonAt(int box, int slot) => Compound(box, slot)?.Mon;

    /// <summary>A throwaway entry holding one Pokémon in box 1 slot 1: the Bank's view and editor of a Cobblemon record.</summary>
    public static SAVCobblemon Holding(NbtCompound mon, IReadOnlyDictionary<string, string> players)
    {
        var box = new NbtCompound();
        box.Set("Slot0", mon.CloneCompound());
        var pc = new NbtCompound();
        pc.SetInt("BoxCount", 1);
        pc.Set("Box0", box);
        var player = mon.GetString("PokemonOriginalTrainer") is { Length: > 0 } uuid && players.ContainsKey(uuid) ? uuid : "bank";
        return new SAVCobblemon(new CobblemonPack
        {
            Kind = CobblemonPackKind.Save,
            Boxes = 1,
            Players = players,
            Files = [new CobblemonPackFile(CobblemonPackFile.Pc, player + ".dat", Nbt.Write(pc, gzip: true))],
        });
    }

    /// <summary>The compound a changed Pokémon starts from: its own slot's while it is the same Pokémon,
    /// else the one kept when it last left Cobblemon. <c>Arrived</c>: the compound is not this slot's own.</summary>
    private (NbtCompound? Template, bool Arrived) Template(int index, PKM pk)
    {
        if (_source[index] is { } source && _loaded[index] is { } loaded)
        {
            var before = Decrypted(loaded);
            if (before.EncryptionConstant == pk.EncryptionConstant && before.PID == pk.PID) return (source, false);
        }
        // A Pokémon that moved between slots of this entry.
        for (var i = 0; i < _source.Length; i++)
        {
            if (_source[i] is not { } other || _loaded[i] is not { } bytes) continue;
            var was = Decrypted(bytes);
            if (was.EncryptionConstant == pk.EncryptionConstant && was.PID == pk.PID) return (other, true);
        }
        return CobblemonOriginals.Find(pk) is { } kept ? (kept, true) : (null, false);
    }

    /// <summary>
    /// The Pokémon as written: given Cobblemon's own met data when it has only the side mod's (see
    /// <see cref="CobblemonConverter.AddNativeMet"/>), on a copy, so the compound as read stays as read.
    /// </summary>
    private static NbtCompound WithNativeMet(NbtCompound mon)
    {
        if (!CobblemonConverter.LacksNativeMet(mon)) return mon;
        var copy = mon.CloneCompound();
        CobblemonConverter.AddNativeMet(copy);
        return copy;
    }

    private CobblemonPack WriteSave()
    {
        var files = new List<CobblemonPackFile>();
        var used = new HashSet<(int, int)>();

        if (_layout.Party is { } partyRoot && _pack.File(CobblemonPackFile.Party) is { } partyFile)
        {
            var party = partyRoot.CloneCompound();
            // Each Pokémon still where it was keeps its slot's name; the others take the lowest free ones.
            var entries = Enumerable.Range(0, PartySlots).Select(slot => (Slot: slot, Entry: Compound(-1, slot))).Where(e => e.Entry is not null).ToList();
            var names = new Dictionary<int, int>();
            foreach (var (slot, entry) in entries)
                if (_source[slot] is { } source && ReferenceEquals(entry!.Value.Mon, source) && _partyNames[slot] >= 0) names[slot] = _partyNames[slot];
            foreach (var (slot, _) in entries.Where(e => !names.ContainsKey(e.Slot)))
                names[slot] = Enumerable.Range(0, PartySlots).First(n => !names.ContainsValue(n));
            var keep = names.Values.Select(n => $"Slot{n}").ToHashSet();
            foreach (var name in party.Names.Where(n => n.StartsWith("Slot", StringComparison.Ordinal) && int.TryParse(n.AsSpan(4), out _) && !keep.Contains(n)).ToList())
                party.Remove(name);
            foreach (var (slot, entry) in entries) party.Set($"Slot{names[slot]}", WithNativeMet(entry!.Value.Mon));
            files.Add(partyFile with { Bytes = UnchangedOr(partyRoot, party, partyFile.Bytes, _layout.PartyGzip, _layout.PartyRoot) });
        }

        if (_layout.Pc is { } pcRoot && _pack.File(CobblemonPackFile.Pc) is { } pcFile)
        {
            var pc = pcRoot.CloneCompound();
            for (var box = 0; box < _layout.Boxes; box++)
            {
                var holder = pc.GetCompound($"Box{box}") ?? new NbtCompound();
                // A name as Cobblemon keeps it: none for a box left as "Box N", so an unnamed box stays the same bytes.
                if (_boxNames.TryGetValue(box, out var boxName)) holder.SetString(BoxNameKey, boxName);
                else holder.Remove(BoxNameKey);
                for (var slot = 0; slot < BoxSlots; slot++)
                {
                    // Set keeps a slot where the file had it, so an untouched box is the same bytes.
                    if (Compound(box, slot) is not { } entry) { holder.Remove($"Slot{slot}"); continue; }
                    holder.Set($"Slot{slot}", WithNativeMet(entry.Mon));
                    used.Add((box, slot));
                }
                if (holder.Count > 0 || pc.Has($"Box{box}")) pc.Set($"Box{box}", holder);
            }
            // Pokémon PKForge cannot read (a species the games do not have) go back where they were, or
            // to the first free slot if that one was taken meanwhile; never lost.
            foreach (var (box, slot, mon) in _unreadable)
            {
                var place = box >= 0 && slot >= 0 && !used.Contains((box, slot)) && !(pc.GetCompound($"Box{box}")?.Has($"Slot{slot}") ?? false) ? (box, slot) : FreeSlot(pc, used);
                var holder = pc.GetCompound($"Box{place.Item1}") ?? new NbtCompound();
                holder.Set($"Slot{place.Item2}", mon);
                pc.Set($"Box{place.Item1}", holder);
                used.Add(place);
            }
            var count = pc.GetInt("BoxCount", DefaultBoxes);
            var highest = pc.Names.Select(n => n.StartsWith("Box", StringComparison.Ordinal) && int.TryParse(n.AsSpan(3), out var b) ? b + 1 : 0).DefaultIfEmpty(0).Max();
            if (Math.Max(_layout.Boxes, highest) > count) pc.SetInt("BoxCount", Math.Max(_layout.Boxes, highest));
            files.Add(pcFile with { Bytes = UnchangedOr(pcRoot, pc, pcFile.Bytes, _layout.PcGzip, _layout.PcRoot) });
        }
        else if (_layout.Party is not null && _unreadable.Count > 0 && files.Count > 0)
        {
            // A party-only entry: unreadable party Pokémon go back into the party's free slots.
            var party = Nbt.Read(files[0].Bytes);
            foreach (var (_, _, mon) in _unreadable)
            {
                var free = Enumerable.Range(0, PartySlots).FirstOrDefault(i => !party.Has($"Slot{i}"), -1);
                if (free >= 0) party.Set($"Slot{free}", mon);
            }
            files[0] = files[0] with { Bytes = Nbt.Write(party, _layout.PartyGzip, _layout.PartyRoot) };
        }
        files.AddRange(_pack.Files.Where(f => f.Role is not (CobblemonPackFile.Party or CobblemonPackFile.Pc)));
        return new CobblemonPack { Kind = _pack.Kind, Boxes = _pack.Boxes, Players = _pack.Players, Files = files };
    }

    private (int, int) FreeSlot(NbtCompound pc, HashSet<(int, int)> used)
    {
        for (var box = 0; ; box++)
            for (var slot = 0; slot < BoxSlots; slot++)
                if (!used.Contains((box, slot)) && !(pc.GetCompound($"Box{box}")?.Has($"Slot{slot}") ?? false))
                    return (box, slot);
    }

    /// <summary>The file's own bytes when nothing in it changed (gzip is not byte-stable), else written anew.</summary>
    private static byte[] UnchangedOr(NbtCompound before, NbtCompound after, byte[] original, bool gzip, string rootName) =>
        Nbt.Bytes(before).AsSpan().SequenceEqual(Nbt.Bytes(after)) ? original : Nbt.Write(after, gzip, rootName);

    private CobblemonPack WriteLegacy()
    {
        var files = new List<CobblemonPackFile>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var box = 0; box < _layout.Boxes; box++)
        for (var slot = 0; slot < BoxSlots; slot++)
        {
            var index = Index(box, slot);
            var span = SlotSpan(box, slot);
            if (span.IndexOfAnyExcept((byte)0) < 0) continue;
            var original = _fileNames[index] is { } kept ? _pack.Files.FirstOrDefault(f => f.Name == kept) : null;
            if (original is not null && _loaded[index] is { } loaded && span.SequenceEqual(loaded))
            {
                files.Add(original);
                names.Add(original.Name);
                continue;
            }
            if (Compound(box, slot) is not { } entry) continue;
            var name = CobblemonLegacyJson.FileName(entry.Pk, box, slot);
            for (var n = 2; names.Contains(name); n++) name = Path.GetFileNameWithoutExtension(CobblemonLegacyJson.FileName(entry.Pk, box, slot)) + $"_{n}.json";
            names.Add(name);
            files.Add(new CobblemonPackFile(CobblemonPackFile.Mon, name, CobblemonLegacyJson.Write(entry.Mon, entry.Pk, box, slot)));
        }
        // Files that were never Pokémon (notes, Transporter's own pc.dat) stay as they were.
        foreach (var file in _pack.Files)
            if (file.Role != CobblemonPackFile.Mon || CobblemonLegacyJson.Read(file.Bytes) is null)
                if (names.Add(file.Name)) files.Add(file);
        // The folder's own files in their own order, new ones after: an untouched folder is the same pack.
        var order = _pack.Files.Select((f, i) => (f.Name, i)).ToDictionary(p => p.Name, p => p.i, StringComparer.OrdinalIgnoreCase);
        files = [.. files.OrderBy(f => order.TryGetValue(f.Name, out var i) && _pack.Files[i].Bytes.AsSpan().SequenceEqual(f.Bytes) ? i : int.MaxValue)];
        return new CobblemonPack { Kind = _pack.Kind, Boxes = _pack.Boxes, Players = _pack.Players, Files = files };
    }

    // ---- SaveFile ----------------------------------------------------------------------------

    protected override string ShortSummary => $"Cobblemon ({_layout.Boxes} boxes)";
    public override string Extension => ".cobblemon";
    protected override SAVCobblemon CloneInternal() => new(CobblemonPack.Read(GetFinalData().Span));
    public override bool ChecksumsValid => true;
    public override string ChecksumInfo => string.Empty;
    public override byte Generation => 9;
    public override EntityContext Context => EntityContext.Gen9;
    public override GameVersion Version { get => GameVersion.SL; set { } }
    public override string GetString(ReadOnlySpan<byte> data) => StringConverter8.GetString(data);
    public override int LoadString(ReadOnlySpan<byte> data, Span<char> destBuffer) => StringConverter8.LoadString(data, destBuffer);
    public override int SetString(Span<byte> destBuffer, ReadOnlySpan<char> value, int maxLength, StringConverterOption option) =>
        StringConverter8.SetString(destBuffer, value, maxLength, option);
    /// <summary>Scarlet and Violet's species data with every species and form present: Cobblemon has them
    /// all (the data holds the ones those games left out too), so none is refused on its way in.</summary>
    public override PersonalTable9SV Personal => Everyone.Value;

    private static readonly Lazy<PersonalTable9SV> Everyone = new(() =>
    {
        var sv = PersonalTable.SV;
        var bytes = new byte[sv.Count * PersonalInfo9SV.SIZE];
        for (var i = 0; i < sv.Count; i++) sv[i].Write().CopyTo(bytes, i * PersonalInfo9SV.SIZE);
        var table = new PersonalTable9SV(bytes);
        for (var i = 1; i < table.Count; i++)
            if (table[i].HP != 0) table[i].IsPresentInGame = true;
        return table;
    });

    public override int MaxEV => EffortValues.Max252;

    /// <summary>Every item Cobblemon has, as well as Scarlet and Violet's.</summary>
    public override ReadOnlySpan<ushort> HeldItems => Items.Value;

    private static readonly Lazy<ushort[]> Items = new(() =>
        [.. Limits.HeldItems.ToArray().Concat(CobblemonTables.KnownItems).Distinct().Order()]);
    public override int GetBoxOffset(int box) => (PartySlots * SIZE_PARTY) + (box * BoxSlots * SIZE_STORED);
    public override int BoxSlotCount => BoxSlots;
    public override int MaxStringLengthTrainer => 12;
    public override int MaxStringLengthNickname => 12;
    public override ushort MaxMoveID => Limits.MaxMoveID;
    public override ushort MaxSpeciesID => Limits.MaxSpeciesID;
    public override int MaxItemID => Limits.MaxItemID;
    public override int MaxBallID => Limits.MaxBallID;
    public override GameVersion MaxGameID => Limits.MaxGameID;
    public override int MaxAbilityID => Limits.MaxAbilityID;
    public override int BoxCount => _layout.HasPcFile || _layout.Kind == CobblemonPackKind.Legacy ? _layout.Boxes : 0;
    public override int GetPartyOffset(int slot) => slot * SIZE_PARTY;
    protected override void SetChecksums() { }
    public override Type PKMType => typeof(PK9);
    protected override PK9 GetPKM(Memory<byte> data) => new(data);
    protected override void DecryptPKM(Span<byte> data) => PokeCrypto.Decrypt8(data);
    public override PK9 BlankPKM => new();
    public override int SIZE_STORED => SizeStored;
    public override int SIZE_PARTY => SizeParty;
    private const string BoxNameKey = "BoxName";

    private static string DefaultBoxName(int box) => $"Box {box + 1}";

    public string GetBoxName(int box) => _boxNames.TryGetValue(box, out var name) ? name : DefaultBoxName(box);

    /// <summary>Renames a box of Cobblemon's PC; empty or "Box N" puts the default back. A Transporter folder has no box names.</summary>
    public void SetBoxName(int box, ReadOnlySpan<char> value)
    {
        if (!_layout.HasPcFile || box < 0 || box >= _layout.Boxes) return;
        var name = value.Trim().ToString();
        if (name.Length == 0 || name == DefaultBoxName(box)) _boxNames.Remove(box);
        else _boxNames[box] = name;
    }
}
