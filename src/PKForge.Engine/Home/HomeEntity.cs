using System.Buffers.Binary;
using System.Security.Cryptography;
using PKForge.Domain;
using PKForge.Engine.Home.Legacy;
using PKHeX.Core;

namespace PKForge.Engine.Home;

/// <summary>
/// One Pokémon as HOME stores it, read from a HOME-Live-Plugin dump or a slot read off the
/// Switch: data version 4 through PKHeX's <see cref="PKH"/>, versions 1–3 through the ported
/// legacy readers. Encrypted or decrypted bytes are both accepted. HOME's own record holds one
/// block of game data per Switch game the Pokémon visited; <see cref="ToGameFormat"/> builds a
/// game file from the right one, the way HOME itself would send it there.
/// </summary>
public sealed class HomeEntity
{
    /// <summary>Header of every HOME record: data version (u16), encryption seed (u64) at 0x02,
    /// payload size (u16) at 0x0E. A zero seed is an empty slot.</summary>
    public const int HeaderSize = 0x10;
    private const int SeedOffset = 0x02, ChecksumOffset = 0x0A, SizeOffset = 0x0E;

    /// <summary>HOME's slot size in memory (HOME 4.1.0): a live box read is 30 of these.</summary>
    public const int SlotSize = 0x330;

    private readonly Func<HomeGameDataFormat, PKM?> _convert;
    private readonly Func<HomeGameDataFormat, bool> _has;

    /// <summary>The Pokémon (PKH, or PH1–PH3), as PKHeX models it.</summary>
    public PKM Pokemon { get; }

    public int DataVersion { get; }

    /// <summary>HOME's unique id for it; 0 when the record has none (never for a real HOME slot).</summary>
    public ulong Tracker { get; }

    /// <summary>The decrypted record, exactly as read (what PKForge keeps on disk).</summary>
    public byte[] Decrypted { get; }

    /// <summary>SHA-256 of <see cref="Decrypted"/>, as hex: a changed HOME copy has another.</summary>
    public string Hash { get; }

    private HomeEntity(PKM pokemon, int version, ulong tracker, byte[] decrypted,
        Func<HomeGameDataFormat, bool> has, Func<HomeGameDataFormat, PKM?> convert)
    {
        Pokemon = pokemon;
        DataVersion = version;
        Tracker = tracker;
        Decrypted = decrypted;
        // The header's checksum (0x0A) is only filled in when HOME encrypts the record: left out,
        // so the same Pokémon hashes alike from an encrypted and a decrypted dump.
        var content = decrypted.ToArray();
        if (content.Length >= SizeOffset) content.AsSpan(ChecksumOffset, 4).Clear();
        Hash = Convert.ToHexString(SHA256.HashData(content));
        _has = has;
        _convert = convert;
    }

    /// <summary>
    /// Reads one HOME record (a dump file, or one slot of a live box read; trailing bytes past
    /// the record are ignored). Null when the bytes are an empty slot or not a HOME Pokémon.
    /// </summary>
    /// <summary>True when a HOME slot holds nothing (HOME seeds every record it stores, so an empty
    /// slot is one with no seed). A slot that holds something <see cref="Read"/> cannot read is not one.</summary>
    public static bool IsEmptySlot(ReadOnlySpan<byte> bytes) =>
        bytes.Length < HeaderSize || BinaryPrimitives.ReadUInt64LittleEndian(bytes[SeedOffset..]) == 0;

    public static HomeEntity? Read(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < HeaderSize) return null;
        if (BinaryPrimitives.ReadUInt64LittleEndian(bytes[SeedOffset..]) == 0) return null;
        var size = HeaderSize + BinaryPrimitives.ReadUInt16LittleEndian(bytes[SizeOffset..]);
        if (size > bytes.Length) return null;
        var data = bytes[..size].ToArray();
        var version = BinaryPrimitives.ReadUInt16LittleEndian(data);
        try
        {
            return version switch
            {
                4 => FromPkh(new PKH(data)),
                3 => FromPh3(new PH3(data)),
                2 => FromPh2(new PH2(data)),
                1 => FromPh1(new PH1(data)),
                _ => null,
            };
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or IndexOutOfRangeException)
        {
            return null; // a torn or foreign record is not a Pokémon
        }
    }

    private static HomeEntity? Valid(PKM pk, int version, ulong tracker, Func<HomeGameDataFormat, bool> has, Func<HomeGameDataFormat, PKM?> convert)
    {
        if (pk.Species is 0 || pk.Species >= (ushort)Species.MAX_COUNT) return null;
        return new HomeEntity(pk, version, tracker, DecryptedRecord(pk), has, convert);
    }

    /// <summary>
    /// The record's decrypted bytes, the same whether it was read encrypted or not: as PKHeX writes
    /// it back. PKHeX cannot write back a record holding a Champions block (it leaves that block out
    /// of the record's length and runs past its end), so such a record keeps its bytes exactly as
    /// they were read: their own header says how long they are.
    /// </summary>
    private static byte[] DecryptedRecord(PKM pk)
    {
        var decrypted = new byte[pk.SIZE_STORED];
        try
        {
            var written = pk.WriteDecryptedDataStored(decrypted);
            return written > 0 && written < decrypted.Length ? decrypted[..written] : decrypted;
        }
        catch (Exception error) when (error is IndexOutOfRangeException or ArgumentException)
        {
            var read = pk.Data;
            var length = HeaderSize + BinaryPrimitives.ReadUInt16LittleEndian(read[SizeOffset..]);
            return read[..Math.Min(length, read.Length)].ToArray();
        }
    }

    // Each conversion works on a clone: PKHeX keeps the game data a conversion makes in the record
    // itself, which would then claim HOME holds data for a game it never sent the Pokémon to.
    private static HomeEntity? FromPkh(PKH pk) => Valid(pk, 4, pk.Tracker, format => format switch
    {
        HomeGameDataFormat.PB7 => pk.DataPB7 is not null,
        HomeGameDataFormat.PK8 => pk.DataPK8 is not null,
        HomeGameDataFormat.PA8 => pk.DataPA8 is not null,
        HomeGameDataFormat.PB8 => pk.DataPB8 is not null,
        HomeGameDataFormat.PK9 => pk.DataPK9 is not null,
        HomeGameDataFormat.PC9 => pk.DataPC9 is not null,
        HomeGameDataFormat.PA9 => pk.DataPA9 is not null,
        _ => false,
    }, format => pk.Clone().ConvertToPKM(format));

    private static HomeEntity? FromPh3(PH3 pk) => Valid(pk, 3, pk.Tracker, format => format switch
    {
        HomeGameDataFormat.PB7 => pk.DataPB7 is not null,
        HomeGameDataFormat.PK8 => pk.DataPK8 is not null,
        HomeGameDataFormat.PA8 => pk.DataPA8 is not null,
        HomeGameDataFormat.PB8 => pk.DataPB8 is not null,
        HomeGameDataFormat.PK9 => pk.DataPK9 is not null,
        HomeGameDataFormat.PA9 => pk.DataPA9 is not null,
        _ => false,
    }, format => pk.Clone().ConvertToPKM(format));

    private static HomeEntity? FromPh2(PH2 pk) => Valid(pk, 2, pk.Tracker, format => format switch
    {
        HomeGameDataFormat.PB7 => pk.DataPB7 is not null,
        HomeGameDataFormat.PK8 => pk.DataPK8 is not null,
        HomeGameDataFormat.PA8 => pk.DataPA8 is not null,
        HomeGameDataFormat.PB8 => pk.DataPB8 is not null,
        HomeGameDataFormat.PK9 => pk.DataPK9 is not null,
        _ => false,
    }, format => pk.Clone().ConvertToPKM(format));

    private static HomeEntity? FromPh1(PH1 pk) => Valid(pk, 1, pk.Tracker, format => format switch
    {
        HomeGameDataFormat.PB7 => pk.DataPB7 is not null,
        HomeGameDataFormat.PK8 => pk.DataPK8 is not null,
        HomeGameDataFormat.PA8 => pk.DataPA8 is not null,
        HomeGameDataFormat.PB8 => pk.DataPB8 is not null,
        _ => false,
    }, format => pk.Clone() switch
    {
        var copy when format == HomeGameDataFormat.PB7 => copy.ConvertToPB7(),
        var copy when format == HomeGameDataFormat.PK8 => copy.ConvertToPK8(),
        var copy when format == HomeGameDataFormat.PA8 => copy.ConvertToPA8(),
        var copy when format == HomeGameDataFormat.PB8 => copy.ConvertToPB8(),
        var copy when format == HomeGameDataFormat.PK9 => copy.ConvertToPK9(),
        _ => null,
    });

    /// <summary>The order a HOME Pokémon is read back in when no game was asked for: Bank arrivals
    /// carry Sword/Shield data, so that comes first (as HOME-Live-Plugin does).</summary>
    private static readonly HomeGameDataFormat[] Fallback =
    [
        HomeGameDataFormat.PK8, HomeGameDataFormat.PB7, HomeGameDataFormat.PB8, HomeGameDataFormat.PA8,
        HomeGameDataFormat.PK9, HomeGameDataFormat.PA9, HomeGameDataFormat.PC9,
    ];

    /// <summary>
    /// A game file of the Pokémon: in <paramref name="preferred"/>'s format when that is a Switch
    /// format HOME can send it to (its own data for that game when it has been there, else made
    /// the way HOME makes it), otherwise from the first game data HOME holds. Null only when HOME
    /// could not make a file at all.
    /// </summary>
    public PKM? ToGameFormat(Type? preferred = null)
    {
        if (preferred is not null && HomeTracking.SwitchFormat(preferred) is var wanted and not HomeGameDataFormat.None)
        {
            try
            {
                if (_convert(wanted) is { } exact) return exact;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException) { }
        }
        foreach (var format in Fallback)
            if (_has(format) && Safe(format) is { } held) return held;
        // A GO or Bank arrival may hold no game data yet: HOME would make Sword/Shield's.
        return Safe(HomeGameDataFormat.PK8) ?? Safe(HomeGameDataFormat.PK9);
    }

    /// <summary>
    /// Where it was really met, when the Sword/Shield data shown for it holds only HOME's stand-in
    /// (<see cref="HomeOrigin"/>) and HOME still has the origin game's own block (Legends: Arceus,
    /// BD/SP, S/V). Null when nothing better than the stand-in is known.
    /// </summary>
    public HomeOriginalMet? OriginalMet()
    {
        if (ToGameFormat() is not { } shown || !HomeOrigin.IsStandIn(shown)) return null;
        var version = HomeOrigin.ShownVersion(shown);
        var format = version switch
        {
            GameVersion.PLA => HomeGameDataFormat.PA8,
            GameVersion.BD or GameVersion.SP => HomeGameDataFormat.PB8,
            GameVersion.SL or GameVersion.VL => HomeGameDataFormat.PK9,
            _ => HomeGameDataFormat.None,
        };
        // Only HOME's own block: without one, a block would be made up from Sword/Shield's.
        if (format == HomeGameDataFormat.None || !_has(format) || Safe(format) is not { } own) return null;
        var place = LocationNames.Of(own, own.MetLocation);
        if (place.Length == 0) return null;
        return new HomeOriginalMet(GameInfo.GetVersionName(version), place, own.MetLevel, own.MetDate?.ToString("yyyy-MM-dd") ?? "");
    }

    /// <summary>Whether HOME holds its own data for that game (it has been there), not data it would make.</summary>
    public bool Holds(HomeGameDataFormat format) => format != HomeGameDataFormat.None && _has(format);

    private PKM? Safe(HomeGameDataFormat format)
    {
        try { return _convert(format); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException) { return null; }
    }

    /// <summary>The generation it was caught or hatched in (from its origin game).</summary>
    public int OriginGeneration => Pokemon.Generation;

    /// <summary>What the HOME section shows and stores for it.</summary>
    public HomeEntryInfo Describe(int? box, int? slot, HomeSource source, DateTimeOffset seen)
    {
        var game = ToGameFormat();
        var level = game?.CurrentLevel ?? Experience.GetLevel(Pokemon.EXP, Pokemon.PersonalInfo.EXPGrowth);
        return new HomeEntryInfo(Tracker, Pokemon.Species, Pokemon.Form, Pokemon.Nickname, Pokemon.OriginalTrainerName,
            level, Pokemon.EXP, Pokemon.IsShiny, box, slot, source, seen, InLatestImport: true, DataVersion, Hash, OriginGeneration);
    }
}
