using PKForge.Engine.Cobblemon;
using PKHeX.Core;
using Xunit;
using Xunit.Abstractions;

namespace PKForge.Engine.Tests.Cobblemon;

/// <summary>Cobblemon Transporter 2: Cobblemon's saves and Transporter 1's files, read and written back,
/// against real files (Fixtures: copies of a few of the creator's own saves and Transporter 1 folders).</summary>
public sealed class CobblemonTests(ITestOutputHelper output)
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Cobblemon", "Fixtures", name);

    private static readonly string[] SaveFixtures = ["harvey-party.dat", "harvey-pc.dat", "server2-pc.dat", "transporter1-pc.dat"];

    private static IEnumerable<NbtCompound> Mons(NbtCompound root)
    {
        foreach (var (_, tag) in root.Entries)
        {
            if (tag is not NbtCompound c) continue;
            if (c.Has("Species")) yield return c;
            else foreach (var m in Mons(c)) yield return m;
        }
    }

    private static IEnumerable<NbtCompound> AllFixtureMons() =>
        SaveFixtures.SelectMany(f => Mons(Nbt.Read(File.ReadAllBytes(Fixture(f)))));

    private static CobblemonPack SavePack(string? party, string? pc, int boxes = 0)
    {
        var files = new List<CobblemonPackFile>();
        if (party is not null) files.Add(new(CobblemonPackFile.Party, "b531aa6c-002f-432c-8d6d-f84ed3d1f66a.dat", File.ReadAllBytes(Fixture(party))));
        if (pc is not null) files.Add(new(CobblemonPackFile.Pc, "b531aa6c-002f-432c-8d6d-f84ed3d1f66a.dat", File.ReadAllBytes(Fixture(pc))));
        return new CobblemonPack { Kind = CobblemonPackKind.Save, Boxes = boxes, Files = files };
    }

    private static CobblemonPack JsonPack() => new()
    {
        Kind = CobblemonPackKind.Legacy,
        Files = [.. Directory.GetFiles(Fixture("json")).Order().Select(f => new CobblemonPackFile(CobblemonPackFile.Mon, Path.GetFileName(f), File.ReadAllBytes(f)))],
    };

    [Fact]
    public void Nbt_reads_and_writes_every_fixture_unchanged()
    {
        foreach (var name in SaveFixtures)
        {
            var bytes = File.ReadAllBytes(Fixture(name));
            var root = Nbt.Read(bytes, out var gzip, out var rootName);
            Assert.True(gzip);
            var raw = Nbt.Write(root, gzip: false, rootName);
            var again = Nbt.Write(Nbt.Read(Nbt.Write(root, gzip: true, rootName)), gzip: false, rootName);
            using var original = new MemoryStream();
            using (var zip = new System.IO.Compression.GZipStream(new MemoryStream(bytes), System.IO.Compression.CompressionMode.Decompress)) zip.CopyTo(original);
            Assert.Equal(original.ToArray(), raw);
            Assert.Equal(raw, again);
        }
    }

    [Fact]
    public void Every_fixture_Pokemon_converts_with_every_id_known()
    {
        var unknown = new List<string>();
        var count = 0;
        foreach (var mon in AllFixtureMons())
        {
            count++;
            var pk = CobblemonConverter.ToPkm(mon);
            Assert.NotNull(pk);
            var name = mon.GetString("Species");
            if (pk.Species == 0) unknown.Add($"species {name}");
            foreach (var move in mon.GetList("MoveSet")?.Items.OfType<NbtCompound>() ?? [])
                if (CobblemonTables.Move(move.GetString("MoveName")) == 0) unknown.Add($"move {move.GetString("MoveName")}");
            if (CobblemonTables.Ability(mon.GetCompound("Ability")?.GetString("AbilityName")) == 0) unknown.Add($"ability {mon.GetCompound("Ability")?.GetString("AbilityName")}");
            var formId = mon.GetString("FormId");
            if (formId is not (null or "normal") && pk.Form == 0) unknown.Add($"form {name} {formId}");
            if (mon.GetCompound("HeldItem")?.GetString("id") is { } item && !item.StartsWith("minecraft:", StringComparison.Ordinal) && CobblemonTables.Item(item) == 0)
                unknown.Add($"item {item}");
        }
        foreach (var u in unknown.Distinct()) output.WriteLine(u);
        Assert.True(count > 200, $"only {count} Pokémon read");
        // Forms only Cobblemon has (a region bias, Valencian) are the base form in the games.
        // Forms Scarlet/Violet cannot hold (Megas, cosplay Pikachu, region biases) are checked by Forms_map_both_ways.
        var real = unknown.Distinct().Where(u => !u.StartsWith("form ", StringComparison.Ordinal)).ToList();
        Assert.True(real.Count == 0, string.Join("; ", real));
    }

    [Fact]
    public void A_Pokemon_back_from_the_games_unchanged_is_its_compound_exactly()
    {
        var differences = 0;
        foreach (var mon in AllFixtureMons())
        {
            var pk = CobblemonConverter.ToPkm(mon)!;
            var pk9 = pk as PK9 ?? (PK9)EntityConverter.ConvertToType(pk, typeof(PK9), out _)!;
            var back = CobblemonConverter.ToCobblemon(pk9, mon);
            if (back.SameAs(mon)) continue;
            // Written on purpose: the side mod's met data also in Cobblemon's own form, and Transporter 1's
            // ribbons as Cobblemon's marks. Nothing else may change.
            var expected = mon.CloneCompound();
            foreach (var key in new[] { "PokemonMetData", "Marks" })
                if (!mon.Has(key) && back.Get(key) is { } added) expected.Set(key, added);
            if (back.SameAs(expected)) continue;
            differences++;
            output.WriteLine($"{mon.GetString("Species")}: {expected.Count} keys expected, {back.Count} written");
            foreach (var (key, tag) in expected.Entries)
                if (back.Get(key) is { } w && !w.SameAs(tag)) output.WriteLine($"  {key}: {Describe(tag)} -> {Describe(w)}");
            foreach (var (key, tag) in mon.Entries)
                if (back.Get(key) is not { } after || !after.SameAs(tag))
                    output.WriteLine($"{mon.GetString("Species")}: {key} {Describe(tag)} -> {(back.Get(key) is { } a ? Describe(a) : "(gone)")}");
            foreach (var key in back.Names.Where(k => !mon.Has(k)))
                output.WriteLine($"{mon.GetString("Species")}: added {key} {Describe(back.Get(key)!)}");
        }
        Assert.Equal(0, differences);
    }

    private static string Describe(NbtTag tag) => tag switch
    {
        NbtString s => $"\"{s.Value}\"",
        NbtInt i => i.Value.ToString(),
        NbtByte b => b.Value.ToString(),
        NbtCompound c => "{" + string.Join(", ", c.Entries.Select(e => $"{e.Key}: {Describe(e.Value)}")) + "}",
        NbtList l => "[" + string.Join(", ", l.Items.Select(Describe)) + "]",
        _ => tag.Type.ToString(),
    };

    [Fact]
    public void A_Transporter_1_Pokemon_keeps_its_game_identity()
    {
        var bayleef = Mons(Nbt.Read(File.ReadAllBytes(Fixture("transporter1-pc.dat")))).First(m => m.GetString("Species") == "cobblemon:bayleef");
        var pk = CobblemonConverter.ToPkm(bayleef)!;
        Assert.Equal(2637726352u, pk.PID);
        Assert.Equal(2637726352u, pk.EncryptionConstant);
        Assert.Equal(666, pk.TID16);
        Assert.Equal(44022, pk.SID16);
        Assert.Equal("ARCHIE", pk.OriginalTrainerName);
        Assert.Equal(GameVersion.CXD, pk.Version);
        Assert.Equal(30001, pk.MetLocation);
        Assert.Equal(new DateOnly(2025, 2, 22), pk.MetDate);
        Assert.True(((IRibbonIndex)pk).GetRibbon(23));
        Assert.Equal(30, pk.CurrentLevel);
        Assert.Equal((ushort)Species.Bayleef, pk.Species);
    }

    [Fact]
    public void The_link_trade_is_an_egg_one_only_for_a_Pokemon_that_left_its_game_as_an_egg()
    {
        var mon = Mons(Nbt.Read(File.ReadAllBytes(Fixture("server2-pc.dat")))).First(m => CobblemonConverter.Transporter1Record(m.GetCompound("PersistentData")) is null);
        var caught = CobblemonConverter.ToPkm(mon)!;
        Assert.Equal(CobblemonConverter.DistantLand, caught.MetLocation);
        Assert.Equal(0, caught.EggLocation);
        Assert.True(CobblemonConverter.IsCobblemonCatch(caught));

        var egg = mon.CloneCompound();
        egg.GetCompound("PersistentData")!.SetBool("IsEgg", true);
        var hatched = CobblemonConverter.ToPkm(egg)!;
        Assert.False(hatched.IsEgg);
        Assert.Equal(Locations.LinkTrade6, hatched.EggLocation);
        Assert.Equal(Locations.LinkTrade6, hatched.MetLocation);
        Assert.Equal(1, hatched.MetLevel);
        Assert.True(CobblemonConverter.IsCobblemonCatch(hatched));
        // Written back and read again, it is still the one that hatched.
        var again = CobblemonConverter.ToPkm(CobblemonConverter.ToCobblemon(hatched, egg))!;
        Assert.Equal((hatched.EggLocation, hatched.MetLocation, hatched.MetLevel), (again.EggLocation, again.MetLocation, again.MetLevel));
    }

    [Fact]
    public void A_side_mod_catch_is_a_link_trade_with_its_date()
    {
        var mon = Mons(Nbt.Read(File.ReadAllBytes(Fixture("server2-pc.dat"))))
            .First(m => m.GetCompound("PersistentData")?.GetString("MetLocation") is { } l && l.StartsWith("minecraft:", StringComparison.Ordinal));
        var pk = CobblemonConverter.ToPkm(mon)!;
        Assert.Equal((GameVersion)0, pk.Version);
        Assert.Equal(CobblemonConverter.DistantLand, pk.MetLocation);
        Assert.Equal(0, pk.EggLocation);
        Assert.Equal(CobblemonConverter.ParseDate(mon.GetCompound("PersistentData")!.GetString("MetDate")), pk.MetDate);
        Assert.NotNull(pk.MetDate);
    }

    [Fact]
    public void Native_met_data_is_read_and_a_lovely_place_has_no_date()
    {
        var mon = Mons(Nbt.Read(File.ReadAllBytes(Fixture("harvey-pc.dat")))).First().CloneCompound();
        var met = new NbtCompound();
        met.SetString("biome", "minecraft:cherry_grove");
        met.SetString("date", "2026-03-14");
        met.SetInt("level", 12);
        met.SetString("variant", "standard");
        mon.Set("PokemonMetData", met);
        var pk = CobblemonConverter.ToPkm(mon)!;
        Assert.Equal(new DateOnly(2026, 3, 14), pk.MetDate);
        Assert.Equal(12, pk.MetLevel);
        Assert.Equal("Cherry Grove", CobblemonConverter.CobblemonMetOf(mon)!.BiomeName);

        // Written back: Cobblemon's met data and the side mod's both.
        var back = CobblemonConverter.ToCobblemon(pk, mon);
        Assert.Equal("minecraft:cherry_grove", back.GetCompound("PokemonMetData")!.GetString("biome"));
        Assert.Equal("minecraft:cherry_grove", back.GetCompound("PersistentData")!.GetString("MetLocation"));

        var lovely = Mons(Nbt.Read(File.ReadAllBytes(Fixture("harvey-pc.dat")))).First().CloneCompound();
        var pd = new NbtCompound();
        pd.SetString("MetLocation", CobblemonConverter.LovelyPlace);
        pd.SetString("MetDate", "2026-12-04");
        lovely.Set("PersistentData", pd);
        Assert.Null(CobblemonConverter.ToPkm(lovely)!.MetDate);
    }

    [Fact]
    public void A_Cobblemon_save_opens_like_a_game_and_writes_back_untouched()
    {
        var pack = SavePack("harvey-party.dat", "harvey-pc.dat");
        var bytes = pack.Write();
        using var session = new SaveEngine().OpenSession(bytes, "Me and Harvey");
        var snapshot = session.Snapshot;
        Assert.Equal(60, snapshot.Slots.Count / 30);
        Assert.True(snapshot.Slots.Count(s => s.Species is not null) >= 6);
        var written = session.Serialize();
        Assert.Equal(bytes, written.ToArray());
    }

    [Fact]
    public void More_boxes_are_written_into_the_PC()
    {
        var pack = SavePack(null, "harvey-pc.dat", boxes: 70);
        var save = new SAVCobblemon(pack);
        Assert.Equal(70, save.BoxCount);
        var pk = save.GetBoxSlotAtIndex(0, 0);
        save.SetBoxSlotAtIndex(pk, 65, 3);
        var written = CobblemonPack.Read(save.Write().Span);
        var pc = Nbt.Read(written.File(CobblemonPackFile.Pc)!.Bytes);
        Assert.Equal(70, pc.GetInt("BoxCount"));
        Assert.Equal(pc.GetCompound("Box0")!.GetCompound("Slot0")!.GetString("Species"), pc.GetCompound("Box65")!.GetCompound("Slot3")!.GetString("Species"));
        // Untouched parts of the file stay as they were.
        var before = Nbt.Read(File.ReadAllBytes(Fixture("harvey-pc.dat")));
        Assert.True(before.GetCompound("BackupStore")!.SameAs(pc.GetCompound("BackupStore")!));
        Assert.True(before.GetList("UnseenWallpapers")!.SameAs(pc.GetList("UnseenWallpapers")!));
    }

    [Fact]
    public void A_Pokemon_from_Scarlet_goes_to_Cobblemon_and_back()
    {
        var originals = new InMemoryCobblemonOriginals();
        CobblemonOriginals.Store = originals;
        var pack = SavePack("harvey-party.dat", "harvey-pc.dat");
        var save = new SAVCobblemon(pack);
        var first = save.GetPartySlotAtIndex(0);

        // Out to Scarlet: it is a PK9 already; it levels up and learns a move there.
        var inScarlet = (PK9)first.Clone();
        inScarlet.CurrentLevel = (byte)Math.Min(100, inScarlet.CurrentLevel + 5);
        inScarlet.Move4 = (ushort)Move.Protect;
        inScarlet.Move4_PP = 10;
        inScarlet.RefreshChecksum();
        save.SetPartySlotAtIndex(save.BlankPKM, 0);

        // Back to Cobblemon, into a box this time.
        save.SetBoxSlotAtIndex(inScarlet, 5, 7);
        var written = CobblemonPack.Read(save.Write().Span);
        var pc = Nbt.Read(written.File(CobblemonPackFile.Pc)!.Bytes);
        var mon = pc.GetCompound("Box5")!.GetCompound("Slot7")!;
        var original = Mons(Nbt.Read(File.ReadAllBytes(Fixture("harvey-party.dat")))).First(m => CobblemonTables.Species(m.GetString("Species")!) == first.Species && CobblemonConverter.UuidText(m) == CobblemonConverter.UuidText(m));
        Assert.Equal(inScarlet.CurrentLevel, mon.GetInt("Level"));
        Assert.Contains(mon.GetList("MoveSet")!.Items.OfType<NbtCompound>(), m => m.GetString("MoveName") == "protect");
        // What the games cannot hold came back as it was.
        var source = Mons(Nbt.Read(File.ReadAllBytes(Fixture("harvey-party.dat")))).First(m => CobblemonConverter.UuidText(m) == CobblemonConverter.UuidText(mon));
        Assert.True(source.GetCompound("PersistentData")!.SameAs(mon.GetCompound("PersistentData")!));
        Assert.Equal(source.GetString("CaughtBall"), mon.GetString("CaughtBall"));
        Assert.NotNull(original);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // as the app does it: the save written without it, and opened again
    public void A_Cobblemon_catch_back_from_Y_is_still_from_Cobblemon(bool reopened)
    {
        CobblemonOriginals.Store = new InMemoryCobblemonOriginals();
        var save = new SAVCobblemon(SavePack(null, "harvey-pc.dat"));
        var (box, slot) = Enumerable.Range(0, save.BoxCount).SelectMany(b => Enumerable.Range(0, save.BoxSlotCount).Select(s => (b, s)))
            .First(p => save.GetBoxSlotAtIndex(p.b, p.s) is { Species: > 0 and <= 649 } pk && CobblemonConverter.IsCobblemonCatch(pk));
        var caught = save.GetBoxSlotAtIndex(box, slot);
        var before = CobblemonConverter.ToPkm(save.CobblemonAt(box, slot)!)!;

        // To Y, which cannot hold Cobblemon as an origin: there it is from Y, met in a distant land.
        var y = BlankSaveFile.Get(GameVersion.Y, "Archie", LanguageID.English);
        var inY = CrossFormatConverter.Convert(caught, y, out _)!.Entity;
        Assert.Equal(GameVersion.Y, inY.Version);
        Assert.Equal(CobblemonConverter.DistantLand, inY.MetLocation);
        // In a Gen 5 game, through Poké Transfer.
        var black = BlankSaveFile.Get(GameVersion.B, "Archie", LanguageID.English);
        Assert.Equal(Locations.Transfer4, CrossFormatConverter.Convert(caught, black, out _)!.Entity.MetLocation);
        save.SetBoxSlotAtIndex(save.BlankPKM, box, slot);
        if (reopened) save = new SAVCobblemon(CobblemonPack.Read(save.Write().Span));

        // Back to Cobblemon, in another slot.
        var back = CrossFormatConverter.Convert(inY, save, out _)!.Entity;
        var free = Enumerable.Range(0, save.BoxSlotCount).First(s => s != slot && save.GetBoxSlotAtIndex(box, s).Species == 0);
        save.SetBoxSlotAtIndex(back, box, free);
        var mon = Nbt.Read(CobblemonPack.Read(save.Write().Span).File(CobblemonPackFile.Pc)!.Bytes)
            .GetCompound($"Box{box}")!.GetCompound($"Slot{free}")!;

        var after = CobblemonConverter.ToPkm(mon)!;
        Assert.Equal(before.Version, after.Version);
        Assert.True(CobblemonConverter.IsCobblemonCatch(after));
        Assert.NotEqual("Y", mon.GetCompound("PersistentData")?.GetString("OriginGame"));
        Assert.Equal((before.MetLevel, before.MetDate), (after.MetLevel, after.MetDate));
    }

    [Theory]
    [InlineData(GameVersion.Y, false, false)]
    [InlineData(GameVersion.US, false, false)]
    [InlineData(GameVersion.US, true, false)] // into the slot it left, in the save still open
    [InlineData(GameVersion.US, false, true)] // the save written without it, and opened again
    public void A_Cobblemon_catch_sent_to_a_3DS_game_and_back_is_still_from_Cobblemon(GameVersion game, bool sameSlot, bool reopened)
    {
        CobblemonOriginals.Store = new InMemoryCobblemonOriginals();
        var cobblemon = new SAVCobblemon(SavePack(null, "harvey-pc.dat"));
        var (box, slot) = Enumerable.Range(0, cobblemon.BoxCount).SelectMany(b => Enumerable.Range(0, cobblemon.BoxSlotCount).Select(s => (b, s)))
            .First(p => cobblemon.GetBoxSlotAtIndex(p.b, p.s) is { Species: > 0 and <= 721 } pk && CobblemonConverter.IsCobblemonCatch(pk));
        var before = CobblemonConverter.ToPkm(cobblemon.CobblemonAt(box, slot)!)!;
        var session = new SaveEngineSession(cobblemon, null);

        // Out to the 3DS game as the app sends it: the slot's export, imported there; Cobblemon lets it go.
        var export = session.ExportSlot(box, slot);
        using var target = new SaveEngineSession(BlankSaveFile.Get(game, "Archie", LanguageID.English), null);
        Assert.True(BankTransfers.TryImport(target, 0, 0, export.Data, out var refusal, export.Format), refusal);
        var inGame = target.ExportSlot(0, 0);
        session.ReleaseSlot(box, slot);
        if (reopened)
        {
            var written = session.Serialize().ToArray();
            session.Dispose();
            session = new SaveEngineSession(new SAVCobblemon(CobblemonPack.Read(written)), null);
        }

        // Back to Cobblemon.
        var to = sameSlot ? slot : Enumerable.Range(0, cobblemon.BoxSlotCount).First(s => s != slot && session.ReadEntity(box, s).IsEmpty);
        Assert.True(BankTransfers.TryImport(session, box, to, inGame.Data, out refusal, inGame.Format), refusal);
        // The open save shows it as from Cobblemon at once, not only once written and opened again.
        Assert.Equal(0, session.GetMetInfo(box, to).Version);
        var mon = Nbt.Read(CobblemonPack.Read(session.Serialize().Span).File(CobblemonPackFile.Pc)!.Bytes)
            .GetCompound($"Box{box}")!.GetCompound($"Slot{to}")!;
        session.Dispose();

        var after = CobblemonConverter.ToPkm(mon)!;
        Assert.Equal((GameVersion)0, after.Version);
        Assert.True(CobblemonConverter.IsCobblemonCatch(after));
        Assert.Equal((before.MetLevel, before.MetDate), (after.MetLevel, after.MetDate));
    }

    [Fact]
    public void A_Pokemon_never_in_Cobblemon_goes_in_and_comes_out_the_same()
    {
        var pk = new PK9
        {
            Species = (ushort)Species.Sprigatito, Form = 0, CurrentLevel = 23, Nature = Nature.Jolly, StatAlignment = Nature.Adamant,
            Ball = (byte)Ball.Dusk, HeldItem = 234, Version = GameVersion.VL, MetLocation = 6, MetLevel = 5, MetDate = new DateOnly(2023, 1, 2),
            TID16 = 12345, SID16 = 54321, PID = 0x12345678, EncryptionConstant = 0x9ABCDEF0, OriginalTrainerName = "Archie", Language = 2,
            Move1 = (ushort)Move.Leafage, Move2 = (ushort)Move.QuickAttack, Move3 = (ushort)Move.Protect, Move1_PPUps = 3,
            IV_HP = 31, IV_ATK = 30, IV_DEF = 29, IV_SPA = 28, IV_SPD = 27, IV_SPE = 26, EV_ATK = 252, EV_SPE = 252,
            Gender = 1, OriginalTrainerFriendship = 120, Ability = (int)Ability.Overgrow, AbilityNumber = 1, TeraTypeOriginal = MoveType.Grass,
            TeraTypeOverride = (MoveType)TeraTypeUtil.OverrideNone, HeightScalar = 10, WeightScalar = 20, Scale = 30,
        };
        pk.HT_SPE = true;
        pk.SetRibbon((int)RibbonIndex.MarkRare);
        pk.AffixedRibbon = (sbyte)RibbonIndex.MarkRare;
        pk.SetMarking(0, MarkingColor.Blue);
        pk.Nickname = "Leafy";
        pk.IsNicknamed = true;
        pk.RefreshChecksum();

        var mon = CobblemonConverter.ToCobblemon(pk, null);
        Assert.Equal("cobblemon:sprigatito", mon.GetString("Species"));
        Assert.Equal("cobblemon:dusk_ball", mon.GetString("CaughtBall"));
        Assert.Equal("cobblemon:leftovers", mon.GetCompound("HeldItem")!.GetString("id"));
        Assert.Equal("cobblemon:adamant", mon.GetString("MintedNature"));
        Assert.Equal("NPC", mon.GetString("PokemonOriginalTrainerType"));
        Assert.Contains(mon.GetList("Marks")!.Items.OfType<NbtString>(), m => m.Value == "cobblemon:mark_rare");
        Assert.False(mon.Has("PokemonMetData")); // no biome: the games' met data is in the record
        Assert.Equal("6", mon.GetCompound("PersistentData")!.GetString("MetLocation"));

        var back = CobblemonConverter.ToPkm(Nbt.FromBytes(Nbt.Bytes(mon)) is NbtCompound c ? c : mon)!;
        Assert.Equal(pk.PID, back.PID);
        Assert.Equal(pk.EncryptionConstant, back.EncryptionConstant);
        Assert.Equal(pk.TID16, back.TID16);
        Assert.Equal(pk.SID16, back.SID16);
        Assert.Equal(pk.OriginalTrainerName, back.OriginalTrainerName);
        Assert.Equal(pk.Version, back.Version);
        Assert.Equal(pk.MetLocation, back.MetLocation);
        Assert.Equal(pk.MetDate, back.MetDate);
        Assert.Equal(pk.Nickname, back.Nickname);
        Assert.Equal(pk.StatAlignment, back.StatAlignment);
        Assert.Equal(pk.HeldItem, back.HeldItem);
        Assert.Equal(pk.Ball, back.Ball);
        Assert.Equal(pk.Move1_PPUps, back.Move1_PPUps);
        Assert.Equal(pk.EXP, back.EXP);
        Assert.True(((PK9)back).HT_SPE);
        Assert.True(((PK9)back).GetRibbon((int)RibbonIndex.MarkRare));
        Assert.Equal(pk.AffixedRibbon, ((PK9)back).AffixedRibbon);
        Assert.Equal(MarkingColor.Blue, ((PK9)back).GetMarking(0));
        Assert.Equal(new[] { pk.IV_HP, pk.IV_ATK, pk.IV_DEF, pk.IV_SPA, pk.IV_SPD, pk.IV_SPE }, new[] { back.IV_HP, back.IV_ATK, back.IV_DEF, back.IV_SPA, back.IV_SPD, back.IV_SPE });
        Assert.Equal(((PK9)pk).Scale, ((PK9)back).Scale);
    }

    [Fact]
    public void Forms_map_both_ways()
    {
        Assert.Equal(1, CobblemonTables.Form((ushort)Species.Vulpix, "alola"));
        Assert.Equal("alola", CobblemonTables.FormId((ushort)Species.Vulpix, 1));
        Assert.Equal(["alolan"], CobblemonTables.FormAspects((ushort)Species.Vulpix, "alola"));
        Assert.NotEqual(0, CobblemonTables.Form((ushort)Species.Rotom, "wash"));
        Assert.NotEqual(0, CobblemonTables.Form((ushort)Species.Lilligant, "hisui"));
        Assert.NotEqual(0, CobblemonTables.Form((ushort)Species.Ursaluna, "bloodmoon"));
        // Forms Scarlet/Violet cannot hold are the base form there (the Cobblemon form stays in the NBT).
        Assert.Equal(0, CobblemonTables.Form((ushort)Species.Pikachu, "rockstar"));
        Assert.Equal(0, CobblemonTables.Form((ushort)Species.Charizard, "megax"));
        Assert.Equal(0, CobblemonTables.Form((ushort)Species.Cyndaquil, "hisuibias"));
    }

    [Fact]
    public void A_Transporter_1_folder_opens_and_writes_back()
    {
        var pack = JsonPack();
        var bytes = pack.Write();
        using var session = new SaveEngine().OpenSession(bytes, "MiniDuncan");
        Assert.Equal(pack.Files.Count, session.Snapshot.Slots.Count(s => s.Species is not null));
        Assert.Equal(bytes, session.Serialize().ToArray());
    }

    [Fact]
    public void The_same_Pokemon_in_a_save_and_in_a_json_file_is_one_Pokemon()
    {
        var nbt = Mons(Nbt.Read(File.ReadAllBytes(Fixture("transporter1-pc.dat")))).First(m => m.GetString("Species") == "cobblemon:bayleef");
        var json = CobblemonLegacyJson.Read(File.ReadAllBytes(Fixture("json/bayleef_2637726352_666_27_5.json")))!;
        var a = CobblemonConverter.ToPkm(nbt)!;
        var b = CobblemonConverter.ToPkm(json.Mon)!;
        Assert.Equal(a.PID, b.PID);
        Assert.Equal(a.EncryptionConstant, b.EncryptionConstant);
        Assert.Equal(a.TID16, b.TID16);
        Assert.Equal(a.Version, b.Version);
        Assert.Equal(a.MetDate, b.MetDate);
        Assert.Equal(a.Move1, b.Move1);
        Assert.Equal(a.IV_HP, b.IV_HP);
    }

    [Fact]
    public void Every_json_age_reads_and_writes_back()
    {
        foreach (var file in Directory.GetFiles(Fixture("json")))
        {
            var legacy = CobblemonLegacyJson.Read(File.ReadAllBytes(file));
            Assert.NotNull(legacy);
            var pk = CobblemonConverter.ToPkm(legacy.Mon)!;
            Assert.NotEqual(0, pk.Species);
            var written = CobblemonLegacyJson.Write(CobblemonConverter.ToCobblemon(pk, legacy.Mon), pk, 1, 2);
            var again = CobblemonLegacyJson.Read(written)!;
            var pk2 = CobblemonConverter.ToPkm(again.Mon)!;
            Assert.Equal(pk.Species, pk2.Species);
            Assert.Equal(pk.PID, pk2.PID);
            Assert.Equal(pk.EncryptionConstant, pk2.EncryptionConstant);
            Assert.Equal(pk.Version, pk2.Version);
            Assert.Equal(pk.MetDate, pk2.MetDate);
            Assert.Equal(pk.Nature, pk2.Nature);
            Assert.Equal(new[] { pk.Move1, pk.Move2, pk.Move3, pk.Move4 }, new[] { pk2.Move1, pk2.Move2, pk2.Move3, pk2.Move4 });
            Assert.Equal(1, again.Box);
            Assert.Equal(2, again.Slot);
        }
    }

    /// <summary>Every Pokémon in the creator's research folder, when it is on this machine (never in CI).</summary>
    [Fact]
    public void Every_sample_save_on_this_machine_reads()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Cobblemon Transporter 2 Development", "Cobblemon Saves & Old Transporter json Format"));
        if (!Directory.Exists(root)) return;
        var count = 0;
        foreach (var file in Directory.EnumerateFiles(root, "*.dat", SearchOption.AllDirectories))
            foreach (var mon in Mons(Nbt.Read(File.ReadAllBytes(file))))
            {
                Assert.NotNull(CobblemonConverter.ToPkm(mon));
                count++;
            }
        foreach (var file in Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories))
        {
            var legacy = CobblemonLegacyJson.Read(File.ReadAllBytes(file));
            Assert.NotNull(legacy);
            Assert.NotNull(CobblemonConverter.ToPkm(legacy.Mon));
            count++;
        }
        output.WriteLine($"{count} Pokémon read");
    }

    [Fact]
    public void A_legacy_folder_puts_each_Pokemon_in_its_own_box_and_slot_and_has_40_boxes()
    {
        var sav = new SAVCobblemon(JsonPack());
        Assert.Equal(40, sav.BoxCount);
        // Transporter 1 counts from 1: Absol's "box_number": 4, "slot_number": 26 is box 4, slot 26.
        Assert.Equal((ushort)Species.Absol, sav.GetBoxSlotAtIndex(3, 25).Species);
        Assert.Equal((ushort)Species.Bayleef, sav.GetBoxSlotAtIndex(27, 5).Species);
        Assert.Equal((ushort)Species.Aromatisse, sav.GetBoxSlotAtIndex(1, 3).Species);
        // And a Pokémon written back keeps its numbers.
        var moved = sav.GetBoxSlotAtIndex(3, 25);
        sav.SetBoxSlotAtIndex(sav.BlankPKM, 3, 25);
        sav.SetBoxSlotAtIndex(moved, 0, 0);
        var written = CobblemonPack.Read(sav.Write().Span);
        var absol = written.Files.Select(f => CobblemonLegacyJson.Read(f.Bytes)).OfType<CobblemonLegacyJson.LegacyMon>()
            .Single(m => m.Mon.GetString("Species") == "cobblemon:absol");
        Assert.Equal((0, 0), (absol.Box, absol.Slot));
        Assert.Contains("\"box_number\": 1", System.Text.Encoding.UTF8.GetString(written.Files.First(f => f.Name.StartsWith("absol_")).Bytes));
    }

    [Fact]
    public void A_Cobblemon_catch_gets_Transporter_1s_trainer_ID_from_its_trainers_name()
    {
        // As Transporter 1's JsonToPB8 makes them (its own output for MiniDuncan): "Mi" → 26957, "ni" → 26990.
        Assert.Equal(((ushort)26957, (ushort)26990), CobblemonConverter.TransporterIds("MiniDuncan"));
        var sav = new SAVCobblemon(JsonPack());
        var absol = sav.GetBoxSlotAtIndex(3, 25);       // its file says 19817/28265: the name decides
        var aromatisse = sav.GetBoxSlotAtIndex(1, 3);   // no tid in its file: made from the name
        Assert.Equal((26957, 26990), (absol.TID16, absol.SID16));
        Assert.Equal((26957, 26990), (aromatisse.TID16, aromatisse.SID16));

        // A player trainer once their name is known; with no name, the Pokémon's own UUID decides.
        var mon = Mons(Nbt.Read(File.ReadAllBytes(Fixture("harvey-pc.dat"))))
            .First(m => m.GetString("PokemonOriginalTrainerType") == "PLAYER" && m.GetCompound("PersistentData")?.Has("TID") != true);
        var named = CobblemonConverter.ToPkm(mon, new CobblemonNames([new(mon.GetString("PokemonOriginalTrainer")!, "Harvey")]))!;
        Assert.Equal(CobblemonConverter.TransporterIds("Harvey"), ((ushort)named.TID16, (ushort)named.SID16));
        var unnamed = CobblemonConverter.ToPkm(mon)!;
        Assert.Equal(named.EncryptionConstant, unnamed.EncryptionConstant);
    }

    [Fact]
    public async Task Originals_kept_on_disk_are_found_before_and_after_they_are_written()
    {
        var folder = Path.Combine(Path.GetTempPath(), "pkforge-originals-" + Guid.NewGuid().ToString("N"));
        try
        {
            var mon = AllFixtureMons().First();
            var store = new FileCobblemonOriginals(folder);
            store.Keep(1, 2, mon);
            Assert.True(store.Find(1, 2)!.SameAs(mon));
            await store.FlushAsync();
            Assert.True(new FileCobblemonOriginals(folder).Find(1, 2)!.SameAs(mon));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public void MiniDuncan_shows_as_ArchieDxncan_with_MiniDuncans_trainer_ID()
    {
        Assert.Equal(CobblemonConverter.TransporterIds("MiniDuncan"), CobblemonConverter.TransporterIds("ArchieDxncan"));
        var mon = Mons(Nbt.Read(File.ReadAllBytes(Fixture("harvey-pc.dat"))))
            .First(m => m.GetString("PokemonOriginalTrainerType") == "PLAYER" && m.GetCompound("PersistentData")?.Has("TID") != true);
        foreach (var name in new[] { "ArchieDxncan", "MiniDuncan" })
        {
            var pk = CobblemonConverter.ToPkm(mon, new CobblemonNames([new(mon.GetString("PokemonOriginalTrainer")!, name)]))!;
            Assert.Equal("ArchieDxncan", pk.OriginalTrainerName);
            Assert.Equal((26957, 26990), (pk.TID16, pk.SID16));
        }
        // A Transporter 1 file of MiniDuncan's: shown as ArchieDxncan, and written back as MiniDuncan's.
        var sav = new SAVCobblemon(JsonPack());
        var aromatisse = sav.GetBoxSlotAtIndex(1, 3);
        Assert.Equal("ArchieDxncan", aromatisse.OriginalTrainerName);
        aromatisse.Nickname = "Changed";
        aromatisse.IsNicknamed = true;
        sav.SetBoxSlotAtIndex(aromatisse, 1, 3);
        var written = CobblemonPack.Read(sav.Write().Span).Files.First(f => f.Name.StartsWith("aromatisse_"));
        Assert.Contains("\"original_trainer\": \"MiniDuncan\"", System.Text.Encoding.UTF8.GetString(written.Bytes));
    }

    [Fact]
    public void Box_names_come_from_Cobblemons_PC_and_a_rename_goes_back_into_it()
    {
        var pack = SavePack("harvey-party.dat", "harvey-pc.dat");
        var sav = new SAVCobblemon(pack);
        Assert.Equal("Box 1", sav.GetBoxName(0));

        // Untouched: the PC file is the same bytes.
        Assert.Equal(pack.File(CobblemonPackFile.Pc)!.Bytes, CobblemonPack.Read(sav.Write().Span).File(CobblemonPackFile.Pc)!.Bytes);

        sav.SetBoxName(0, "Starters");
        sav.SetBoxName(1, "Box 2");
        var written = CobblemonPack.Read(sav.Write().Span);
        var pc = Nbt.Read(written.File(CobblemonPackFile.Pc)!.Bytes);
        Assert.Equal("Starters", pc.GetCompound("Box0")!.GetString("BoxName"));
        Assert.Null(pc.GetCompound("Box1")?.GetString("BoxName"));

        var again = new SAVCobblemon(written);
        Assert.Equal("Starters", again.GetBoxName(0));
        Assert.Equal("Box 2", again.GetBoxName(1));

        // Back to the default: the name leaves the file.
        again.SetBoxName(0, "");
        var cleared = Nbt.Read(CobblemonPack.Read(again.Write().Span).File(CobblemonPackFile.Pc)!.Bytes);
        Assert.Null(cleared.GetCompound("Box0")!.GetString("BoxName"));
    }

    [Fact]
    public void HOME_tracking_follows_Pokemon_from_the_games_and_never_Cobblemon_catches()
    {
        var mons = new[] { "harvey-pc.dat", "server2-pc.dat", "transporter1-pc.dat" }
            .Select(f => new SAVCobblemon(SavePack(null, f)))
            .SelectMany(sav => sav.BoxData.Where(pk => pk.Species > 0))
            .ToList();
        var catches = mons.Where(CobblemonConverter.IsCobblemonCatch).ToList();
        var fromGames = mons.Where(pk => !CobblemonConverter.IsCobblemonCatch(pk)).ToList();
        Assert.NotEmpty(catches);
        Assert.NotEmpty(fromGames);

        Assert.All(catches, pk => Assert.Null(PKForge.Engine.Home.HomeTracking.TrackedSoulOf(pk.Data.ToArray(), "PK9")));
        Assert.All(fromGames, pk => Assert.NotNull(PKForge.Engine.Home.HomeTracking.TrackedSoulOf(pk.Data.ToArray(), "PK9")));
    }

    [Fact]
    public void A_write_gives_side_mod_catches_Cobblemons_own_met_data_so_Cobblemon_shows_it()
    {
        foreach (var fixture in new[] { "server2-pc.dat", "transporter1-pc.dat" })
        {
            var pack = SavePack(null, fixture);
            var before = Mons(Nbt.Read(pack.File(CobblemonPackFile.Pc)!.Bytes)).ToList();
            var sideOnly = before.Count(m => !m.Has("PokemonMetData") && m.GetCompound("PersistentData")?.GetString("MetLocation") is { } l && l.StartsWith("minecraft:", StringComparison.Ordinal));
            Assert.True(sideOnly > 0);

            var written = CobblemonPack.Read(new SAVCobblemon(pack).Write().Span);
            var after = Mons(Nbt.Read(written.File(CobblemonPackFile.Pc)!.Bytes)).ToList();

            Assert.Equal(before.Count, after.Count);
            foreach (var mon in after.Where(m => m.GetCompound("PersistentData")?.GetString("MetLocation") is { } l && l.StartsWith("minecraft:", StringComparison.Ordinal)))
            {
                var native = mon.GetCompound("PokemonMetData");
                Assert.NotNull(native);
                var pd = mon.GetCompound("PersistentData")!;
                Assert.Equal(pd.GetString("MetLocation"), native.GetString("biome"));
                Assert.Equal(pd.GetString("MetDate"), native.GetString("date"));
                Assert.True(native.GetInt("level") > 0);
                Assert.Equal("standard", native.GetString("variant"));
            }
            // Pokémon from the games get none: they have no biome.
            Assert.All(after.Where(m => m.GetCompound("PersistentData")?.GetString("MetLocation") is { } l && ushort.TryParse(l, out _)),
                m => Assert.False(m.Has("PokemonMetData")));

            // Once written, a write with nothing changed is the same bytes again.
            var again = CobblemonPack.Read(new SAVCobblemon(written).Write().Span);
            Assert.Equal(written.File(CobblemonPackFile.Pc)!.Bytes, again.File(CobblemonPackFile.Pc)!.Bytes);
        }
    }

    [Fact]
    public void A_modded_biome_never_becomes_Cobblemons_own_met_data()
    {
        var mon = new NbtCompound();
        mon.SetString("Species", "cobblemon:eevee");
        var pd = new NbtCompound();
        pd.SetString("MetLocation", "terralith:alpine_grove");
        pd.SetString("MetDate", "2025-05-05");
        pd.SetInt("MetLevel", 12);
        mon.Set("PersistentData", pd);

        Assert.False(CobblemonConverter.LacksNativeMet(mon));
        Assert.False(CobblemonConverter.AddNativeMet(mon));
        Assert.False(mon.Has("PokemonMetData"));

        pd.SetString("MetLocation", "minecraft:plains");
        Assert.True(CobblemonConverter.AddNativeMet(mon));
        Assert.Equal(12, mon.GetCompound("PokemonMetData")!.GetInt("level"));
    }

    [Theory]
    [InlineData("cobblemon:crobat", "normal", 169, 0)]
    [InlineData("cobblemon:chatot", "normal", 441, 0)]
    [InlineData("cobblemon:wormadam", "trash", 413, 2)]
    public void A_Legends_Arceus_Pokemon_Scarlet_lacks_still_shows(string species, string form, ushort expected, byte expectedForm)
    {
        // A Pokémon from the games with Transporter 1's record, made into a Legends: Arceus one Scarlet/Violet doesn't have.
        var pc = Nbt.Read(File.ReadAllBytes(Fixture("transporter1-pc.dat")));
        var mon = Mons(pc).First(m => CobblemonConverter.Transporter1Record(m.GetCompound("PersistentData")) is not null).CloneCompound();
        mon.SetString("Species", species);
        mon.SetString("FormId", form);
        mon.GetCompound("PersistentData")!.SetString("OriginGame", "PLA");
        Assert.IsType<PA8>(CobblemonConverter.ToPkm(mon));

        var box = new NbtCompound();
        box.Set("Slot0", mon);
        var root = new NbtCompound();
        root.SetInt("BoxCount", 1);
        root.Set("Box0", box);
        var pack = new CobblemonPack
        {
            Kind = CobblemonPackKind.Save,
            Files = [new(CobblemonPackFile.Pc, "b531aa6c-002f-432c-8d6d-f84ed3d1f66a.dat", Nbt.Write(root, gzip: true))],
        };

        var sav = new SAVCobblemon(pack);
        var shown = sav.GetBoxSlotAtIndex(0, 0);
        Assert.Equal(expected, shown.Species);
        Assert.Equal(expectedForm, shown.Form);
        // Saved untouched, it is the same Pokémon as Cobblemon keeps it.
        Assert.Equal(pack.File(CobblemonPackFile.Pc)!.Bytes, CobblemonPack.Read(sav.Write().Span).File(CobblemonPackFile.Pc)!.Bytes);
    }
}
