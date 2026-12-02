using System.Buffers.Binary;
using PKForge.Engine.Home;
using PKHeX.Core;
using Xunit;

namespace PKForge.Engine.Tests;

/// <summary>
/// HOME records of Pokémon that are in Pokémon Champions, or have been: HOME adds a small
/// Champions block to them, which PKHeX can read but not write back. They must read as any other.
/// </summary>
public sealed class HomeChampionsTests
{
    private static PK9 ScarletPikachu()
    {
        var pk = new PK9
        {
            Species = (ushort)Species.Pikachu, TID16 = 1, SID16 = 2, OriginalTrainerName = "ARCHIE", Version = GameVersion.SL,
            Language = (int)LanguageID.English, MetLocation = 6, MetLevel = 5, Ball = (byte)Ball.Poke, Move1 = (ushort)Move.ThunderShock,
            IV_HP = 31, PID = 0x11112222, EncryptionConstant = 0x33334444, Tracker = 0x0123456789ABCDEF,
        };
        pk.CurrentLevel = 20;
        pk.RefreshChecksum();
        return pk;
    }

    /// <summary>
    /// The HOME record of <paramref name="pk"/> with a Champions block after its game data, laid out
    /// as HOME stores it: the game data's length and the record's length grow by the block, and the
    /// record is padded to 16 bytes again.
    /// </summary>
    private static byte[] WithChampionsBlock(PK9 pk, ChampionsTransferState state)
    {
        var pkh = PKH.ConvertFromPKM(pk);
        pkh.EncryptionSeed = 0x1122334455667788;
        var plain = new byte[pkh.SIZE_STORED];
        pkh.WriteDecryptedDataStored(plain);

        const int header = 0x10;
        var inner = header + BinaryPrimitives.ReadUInt16LittleEndian(plain.AsSpan(0x0E));
        var coreSize = BinaryPrimitives.ReadUInt16LittleEndian(plain.AsSpan(0x10));
        var gameSizeAt = 0x12 + coreSize;
        var gameSize = BinaryPrimitives.ReadUInt16LittleEndian(plain.AsSpan(gameSizeAt));
        var insertAt = gameSizeAt + 2 + gameSize;

        var block = new byte[3 + HomeCrypto.SIZE_4GAME_PC9];
        block[0] = (byte)HomeGameDataFormat.PC9;
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(1), HomeCrypto.SIZE_4GAME_PC9);
        block[3] = (byte)state;
        BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(4), 1_765_000_000);

        var newInner = inner + block.Length;
        var padding = (0x10 - (newInner & 0xF)) & 0xF;
        var record = new byte[newInner + padding];
        plain.AsSpan(0, insertAt).CopyTo(record);
        block.CopyTo(record.AsSpan(insertAt));
        plain.AsSpan(insertAt, inner - insertAt).CopyTo(record.AsSpan(insertAt + block.Length));
        record.AsSpan(newInner).Fill((byte)padding);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(gameSizeAt), (ushort)(gameSize + block.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(0x0E), (ushort)(newInner - header));
        return record;
    }

    [Theory]
    [InlineData(ChampionsTransferState.Returned)]
    [InlineData(ChampionsTransferState.Transferred)]
    public void APokemonThatHasBeenToChampionsReadsAndMatchesItsGameCopy(ChampionsTransferState state)
    {
        var pikachu = ScarletPikachu();
        var record = WithChampionsBlock(pikachu, state);
        Assert.Equal(state, new PKH(record).DataPC9?.State); // the block is really there

        var home = HomeEntity.Read(record);

        Assert.NotNull(home);
        Assert.Equal(pikachu.Tracker, home!.Tracker);
        Assert.IsType<PK9>(home.ToGameFormat());
        Assert.NotNull(HomeTracking.GameCopy(home));
        Assert.Equal(PKForge.Domain.HomeMatchKind.Tracker, HomeMatcher.Match(home, pikachu));
    }

    [Fact]
    public void ItsFingerprintIsTheSameEachTimeItIsRead()
    {
        var home = HomeEntity.Read(WithChampionsBlock(ScarletPikachu(), ChampionsTransferState.Returned))!;

        // PKForge keeps the decrypted record and reads it back from there.
        var again = HomeEntity.Read(home.Decrypted);

        Assert.NotNull(again);
        Assert.Equal(home.Hash, again!.Hash);
        Assert.NotNull(((PKH)again.Pokemon).DataPC9);
    }

    [Fact]
    public void APokemonThatNeverWentToChampionsKeepsTheFingerprintItHadBefore()
    {
        var pkh = PKH.ConvertFromPKM(ScarletPikachu());
        pkh.EncryptionSeed = 0x1122334455667788;
        var plain = new byte[pkh.SIZE_STORED];
        var written = pkh.WriteDecryptedDataStored(plain);

        var home = HomeEntity.Read(plain)!;

        Assert.Equal(plain[..written], home.Decrypted); // as PKHeX writes it, unchanged
    }
}
