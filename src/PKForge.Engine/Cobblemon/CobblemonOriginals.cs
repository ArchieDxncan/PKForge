using PKHeX.Core;

namespace PKForge.Engine.Cobblemon;

/// <summary>
/// Every Cobblemon Pokémon PKForge has read, as Cobblemon saved it (its whole NBT compound), by its
/// identity in the games (encryption constant and PID, which its UUID decides). When a Pokémon comes
/// back to Cobblemon from the games, its compound is the starting point: what the games cannot hold
/// (Minecraft held items, Cobblemon's own balls and aspects, other mods' data, the ride stats…)
/// comes back exactly as it was, and only what changed in the games is written over it.
/// </summary>
public interface ICobblemonOriginalStore
{
    NbtCompound? Find(uint encryptionConstant, uint pid);

    void Keep(uint encryptionConstant, uint pid, NbtCompound mon);
}

/// <summary>Where the engine keeps Cobblemon's originals; the app sets a store on disk at start.</summary>
public static class CobblemonOriginals
{
    public static ICobblemonOriginalStore Store { get; set; } = new InMemoryCobblemonOriginals();

    public static NbtCompound? Find(PKM pk) => Store.Find(pk.EncryptionConstant, pk.PID);

    internal static string Key(uint encryptionConstant, uint pid) => $"{encryptionConstant:x8}{pid:x8}";
}

public sealed class InMemoryCobblemonOriginals : ICobblemonOriginalStore
{
    private readonly Dictionary<string, byte[]> _kept = [];
    private readonly Lock _gate = new();

    public NbtCompound? Find(uint encryptionConstant, uint pid)
    {
        lock (_gate)
            return _kept.TryGetValue(CobblemonOriginals.Key(encryptionConstant, pid), out var bytes) ? (NbtCompound)Nbt.FromBytes(bytes) : null;
    }

    public void Keep(uint encryptionConstant, uint pid, NbtCompound mon)
    {
        var bytes = Nbt.Bytes(mon);
        lock (_gate) _kept[CobblemonOriginals.Key(encryptionConstant, pid)] = bytes;
    }
}

/// <summary>One small file per Pokémon in a folder, written only when it changed.</summary>
public sealed class FileCobblemonOriginals(string folder) : ICobblemonOriginalStore
{
    private readonly Lock _gate = new();

    private string PathOf(uint ec, uint pid) => System.IO.Path.Combine(folder, CobblemonOriginals.Key(ec, pid) + ".nbt");

    public NbtCompound? Find(uint encryptionConstant, uint pid)
    {
        try
        {
            lock (_gate)
            {
                var path = PathOf(encryptionConstant, pid);
                return File.Exists(path) ? Nbt.FromBytes(File.ReadAllBytes(path)) as NbtCompound : null;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    public void Keep(uint encryptionConstant, uint pid, NbtCompound mon)
    {
        try
        {
            var bytes = Nbt.Bytes(mon);
            lock (_gate)
            {
                Directory.CreateDirectory(folder);
                var path = PathOf(encryptionConstant, pid);
                if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) return;
                var temp = path + ".tmp";
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, path, overwrite: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* kept next time it is read */ }
    }
}
