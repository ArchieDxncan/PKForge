using PKHeX.Core;

namespace PKForge.Engine;

/// <summary>
/// A Pokémon as a live trade carries it (Start a Live Trade): pokeldn hosts the Switch with <c>--online</c> and hands
/// the console the partner's record exactly as it came, so PKForge sends what a console of that game would send, and
/// reads the console's record in the same form. Each game's form, from pokeldn's own hosts (interface facts only):
/// <list type="bullet">
/// <item>Sword/Shield: the encrypted 0x158 party record.</item>
/// <item>Brilliant Diamond/Shining Pearl: the encrypted 0x148 stored record.</item>
/// <item>Legends Arceus: the encrypted 0x178 party record.</item>
/// <item>Scarlet/Violet: a four-byte prefix, then the encrypted 0x158 party record.</item>
/// <item>Legends Z-A: a nine-byte header, the encrypted 0x158 party record, then one byte (0: picked).</item>
/// </list>
/// An unencrypted record the console reads as garbage, which it shows as an egg and the game crashes on.
/// </summary>
public static class LiveTradeWire
{
    /// <summary>The games a live trade plays, oldest first.</summary>
    public static readonly IReadOnlyList<TradeGame> Games =
        [TradeGames.SwordShield, TradeGames.BrilliantDiamond, TradeGames.LegendsArceus, TradeGames.ScarletViolet, TradeGames.LegendsZA];

    // Record sizes (PKHeX keeps its own internal): Gen 8 and 9 stored 0x148 and party 0x158; Legends Arceus 0x168 and 0x178.
    private const int Stored8 = 0x148, Party8 = 0x158, StoredArceus = 0x168, PartyArceus = 0x178;

    private static readonly byte[] ScarletPrefix = [0xBC, 0x81, 0x58, 0x01];
    private static readonly byte[] ZaHeader = [0x01, 0x01, 0xB9, 0x03, 0x00, 0xBC, 0x81, 0x58, 0x01];

    /// <summary><paramref name="record"/> (the game's own record, encrypted or not, stored or party) as the console takes it.</summary>
    public static byte[] ToWire(TradeGame game, byte[] record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var entity = Entity(game, record) ?? throw new ArgumentException($"Not a {game.Name} record.", nameof(record));
        if (game == TradeGames.BrilliantDiamond)
        {
            var stored = new byte[entity.SIZE_STORED];
            entity.WriteEncryptedDataStored(stored);
            return stored;
        }
        // A box Pokémon carries no battle stats: they are worked out, as a game does putting it in the party.
        if (!entity.PartyStatsPresent) entity.ResetPartyStats();
        var party = new byte[entity.SIZE_PARTY];
        entity.WriteEncryptedDataParty(party);
        if (game == TradeGames.ScarletViolet) return [.. ScarletPrefix, .. party];
        if (game == TradeGames.LegendsZA) return [.. ZaHeader, .. party, 0];
        return party;
    }

    /// <summary>The console's record in <paramref name="wire"/> as the game's own unencrypted party record, or null when
    /// it isn't one.</summary>
    public static byte[]? FromWire(TradeGame game, byte[] wire)
    {
        ArgumentNullException.ThrowIfNull(wire);
        var body = wire;
        if (game == TradeGames.ScarletViolet)
        {
            if (wire.Length != ScarletPrefix.Length + Party8 || !wire.AsSpan(0, ScarletPrefix.Length).SequenceEqual(ScarletPrefix))
                return null;
            body = wire[ScarletPrefix.Length..];
        }
        else if (game == TradeGames.LegendsZA)
        {
            if (wire.Length != ZaHeader.Length + Party8 + 1) return null;
            body = wire[ZaHeader.Length..^1];
        }
        if (Entity(game, body) is not { } entity) return null;
        var plain = new byte[entity.SIZE_PARTY];
        entity.WriteDecryptedDataParty(plain);
        return plain;
    }

    /// <summary>The trainer holding the Pokémon in <paramref name="record"/> (the game's own record): its original trainer
    /// while it is with them, else its handling trainer. For the console's offer, the player; null when unreadable.</summary>
    public static string? Holder(TradeGame game, byte[] record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (Entity(game, record) is not { } entity) return null;
        var name = entity.CurrentHandler == 0 ? entity.OriginalTrainerName : entity.HandlingTrainerName;
        return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
    }

    private static PKM? Entity(TradeGame game, byte[] data)
    {
        var copy = data.ToArray();
        return game.Key switch
        {
            "swsh" when copy.Length is Stored8 or Party8 => new PK8(copy),
            "bdsp" when copy.Length is Stored8 or Party8 => new PB8(copy),
            "pla" when copy.Length is StoredArceus or PartyArceus => new PA8(copy),
            "sv" when copy.Length is Stored8 or Party8 => new PK9(copy),
            "za" when copy.Length is Stored8 or Party8 => new PA9(copy),
            _ => null,
        };
    }
}
