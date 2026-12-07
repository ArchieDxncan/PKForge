using PKForge.Domain;
using PKHeX.Core;
using Xunit;

namespace PKForge.Engine.Tests;

/// <summary>Moves Let's Go has carry over to it; each one it does not have is left blank.</summary>
public class LetsGoMovesTests
{
    private static PK8 SwordArticuno(params Move[] moves)
    {
        var pk = new PK8
        {
            Species = (ushort)Species.Articuno, PID = 0x2468ACE0, EncryptionConstant = 0x13579BDF,
            TID16 = 1234, SID16 = 5678, OriginalTrainerName = "ARCHIE", Version = GameVersion.GO,
            Language = (int)LanguageID.English, MetLocation = Locations.GO8, MetLevel = 30, Ball = (byte)Ball.Poke,
        };
        pk.SetMoves([.. moves.Select(m => (ushort)m)]);
        pk.Nickname = SpeciesName.GetSpeciesNameGeneration(pk.Species, (int)LanguageID.English, 8);
        pk.CurrentLevel = 50;
        pk.HealPP();
        pk.ResetPartyStats();
        pk.RefreshChecksum();
        return pk;
    }

    private static byte[] Bytes(PKM pk)
    {
        var data = new byte[pk.SIZE_PARTY];
        pk.WriteDecryptedDataParty(data);
        return data;
    }

    private static PB7 SendToLetsGo(PK8 pk, out IReadOnlyList<string> warnings)
    {
        var engine = new SaveEngine();
        using var session = (SaveEngineSession)engine.OpenSession(LetsGoPartyTests.SaveWithPartyOfTwo(), "Pokémon Let's Go, Eevee!", SaveFormat.Auto);
        var report = session.ImportSlotWithReport(1, 0, Bytes(pk), out var refusal, "PK8");
        Assert.True(report is not null, refusal);
        warnings = report!.Warnings;
        return (PB7)EntityBytes.Parse(session.ExportSlot(1, 0).Data, "PB7")!;
    }

    [Fact]
    public void Moves_Let_s_Go_has_carry_over_and_the_rest_are_blank()
    {
        Assert.True(LetsGoMoves.Has((ushort)Move.IceBeam));
        Assert.True(LetsGoMoves.Has((ushort)Move.Fly));
        Assert.False(LetsGoMoves.Has((ushort)Move.Hurricane));
        Assert.False(LetsGoMoves.Has((ushort)Move.FreezeDry));

        var arrived = SendToLetsGo(SwordArticuno(Move.Hurricane, Move.IceBeam, Move.FreezeDry, Move.Fly), out var warnings);

        Assert.Equal([(ushort)Move.IceBeam, (ushort)Move.Fly, 0, 0], new[] { arrived.Move1, arrived.Move2, arrived.Move3, arrived.Move4 });
        Assert.Contains(warnings, w => w.Contains("Hurricane", StringComparison.Ordinal) && w.Contains("left blank", StringComparison.Ordinal));
    }

    [Fact]
    public void Nothing_is_put_in_place_of_a_move_Let_s_Go_does_not_have()
    {
        // Moves past Let's Go's range: the downgrade alone would refill them with level-up moves.
        var arrived = SendToLetsGo(SwordArticuno(Move.IceBeam, Move.Snarl, Move.FreezeDry), out _);

        Assert.Equal([(ushort)Move.IceBeam, 0, 0, 0], new[] { arrived.Move1, arrived.Move2, arrived.Move3, arrived.Move4 });
    }
}
