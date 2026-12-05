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

/// <summary>
/// One small file per Pokémon in a folder, written only when it changed. Files are written in the
/// background: opening a save never waits for them (a first open of a big folder kept one file per
/// Pokémon, each a write the antivirus looks at). Until a file is written its Pokémon is found in memory.
/// </summary>
public sealed class FileCobblemonOriginals(string folder) : ICobblemonOriginalStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, byte[]> _pending = [];
    private Task _writer = Task.CompletedTask;

    private string PathOf(string key) => System.IO.Path.Combine(folder, key + ".nbt");

    public NbtCompound? Find(uint encryptionConstant, uint pid)
    {
        var key = CobblemonOriginals.Key(encryptionConstant, pid);
        try
        {
            byte[]? bytes;
            lock (_gate)
            {
                if (!_pending.TryGetValue(key, out bytes))
                {
                    var path = PathOf(key);
                    bytes = File.Exists(path) ? File.ReadAllBytes(path) : null;
                }
            }
            return bytes is null ? null : Nbt.FromBytes(bytes) as NbtCompound;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    public void Keep(uint encryptionConstant, uint pid, NbtCompound mon)
    {
        // Copied now: the compound may change after this call.
        var bytes = Nbt.Bytes(mon);
        lock (_gate)
        {
            _pending[CobblemonOriginals.Key(encryptionConstant, pid)] = bytes;
            if (_writer.IsCompleted) _writer = Task.Run(WritePending);
        }
    }

    /// <summary>Waits for the files still to be written (tests, and before the app closes).</summary>
    public Task FlushAsync()
    {
        lock (_gate) return _writer;
    }

    private void WritePending()
    {
        while (true)
        {
            string key;
            byte[] bytes;
            lock (_gate)
            {
                if (_pending.Count == 0) return;
                (key, bytes) = _pending.First();
            }
            try
            {
                Directory.CreateDirectory(folder);
                var path = PathOf(key);
                if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                {
                    var temp = path + ".tmp";
                    File.WriteAllBytes(temp, bytes);
                    File.Move(temp, path, overwrite: true);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* kept next time it is read */ }
            lock (_gate)
            {
                // Done, unless a newer copy came in while this one was written.
                if (_pending.TryGetValue(key, out var now) && ReferenceEquals(now, bytes)) _pending.Remove(key);
            }
        }
    }
}
