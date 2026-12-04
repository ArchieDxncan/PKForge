using System.Security.Cryptography;
using System.Text;
using PKForge.App.Services;

namespace PKForge.App.Platforms.Windows;

/// <summary>
/// Cries as Windows' media player can play them. PokeAPI's cries all end in .ogg, but its
/// "latest" set is MP3 inside, and its "legacy" set is Ogg Vorbis, which Windows plays only with an
/// optional codec pack. An MP3 is played as an .mp3; a Vorbis cry is decoded once into a WAV. Both
/// sit in a small folder of the app's cache, the least recently heard trimmed first.
/// </summary>
internal static class WindowsCryFiles
{
    private const int Kept = 200;
    private static readonly object Gate = new();

    private static string Folder => Path.Combine(FileSystem.CacheDirectory, "cries-play");

    /// <summary>A file Windows plays for the cry at <paramref name="path"/>: a converted copy, or the file itself.</summary>
    public static string Playable(string path)
    {
        var head = new byte[4];
        using (var file = File.OpenRead(path))
            if (file.Read(head, 0, head.Length) < head.Length) return path;
        var vorbis = head is [(byte)'O', (byte)'g', (byte)'g', (byte)'S'];
        var mp3 = head is [(byte)'I', (byte)'D', (byte)'3', _] || (head[0] == 0xFF && (head[1] & 0xE0) == 0xE0);
        if (!vorbis && !mp3) return path;

        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path))))[..24];
        var target = Path.Combine(Folder, name + (vorbis ? ".wav" : ".mp3"));
        lock (Gate)
        {
            if (File.Exists(target) && File.GetLastWriteTimeUtc(target) >= File.GetLastWriteTimeUtc(path))
            {
                File.SetLastAccessTimeUtc(target, DateTime.UtcNow);
                return target;
            }
            Directory.CreateDirectory(Folder);
            var partial = target + ".part";
            if (vorbis) DecodeToWav(path, partial);
            else File.Copy(path, partial, overwrite: true);
            File.Move(partial, target, overwrite: true);
            Trim();
            return target;
        }
    }

    /// <summary>Forgets every converted cry (the cry cache was cleared).</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            try { if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    // 16-bit PCM WAV of the whole Vorbis stream (a cry is a second or two).
    private static void DecodeToWav(string source, string target)
    {
        using var reader = new NVorbis.VorbisReader(source);
        var channels = reader.Channels;
        var rate = reader.SampleRate;
        using var pcm = new MemoryStream();
        var buffer = new float[channels * 4096];
        int read;
        while ((read = reader.ReadSamples(buffer, 0, buffer.Length)) > 0)
            for (var i = 0; i < read; i++)
            {
                var sample = (short)Math.Clamp(MathF.Round(buffer[i] * short.MaxValue), short.MinValue, short.MaxValue);
                pcm.WriteByte((byte)sample);
                pcm.WriteByte((byte)(sample >> 8));
            }
        using var file = File.Create(target);
        using var writer = new BinaryWriter(file);
        var data = (int)pcm.Length;
        writer.Write("RIFF"u8);
        writer.Write(36 + data);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1); // PCM
        writer.Write((short)channels);
        writer.Write(rate);
        writer.Write(rate * channels * 2);
        writer.Write((short)(channels * 2));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(data);
        writer.Flush();
        pcm.Position = 0;
        pcm.CopyTo(file);
    }

    private static void Trim()
    {
        try
        {
            foreach (var old in new DirectoryInfo(Folder).EnumerateFiles()
                         .OrderByDescending(f => f.LastAccessTimeUtc > f.LastWriteTimeUtc ? f.LastAccessTimeUtc : f.LastWriteTimeUtc)
                         .Skip(Kept))
                old.Delete();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppLog.Info("cries", $"Could not trim the played cries: {error.Message}");
        }
    }
}
