using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace PKForge.Engine.Cobblemon;

/// <summary>Minecraft's NBT tag types, by their id in the file.</summary>
public enum NbtType : byte
{
    End = 0, Byte = 1, Short = 2, Int = 3, Long = 4, Float = 5, Double = 6,
    ByteArray = 7, String = 8, List = 9, Compound = 10, IntArray = 11, LongArray = 12,
}

/// <summary>One NBT value. Reading a file and writing it back gives the same tags, in the same order.</summary>
public abstract class NbtTag
{
    public abstract NbtType Type { get; }

    public abstract NbtTag Clone();

    /// <summary>Same type and same value, all the way down (compound order ignored).</summary>
    public abstract bool SameAs(NbtTag other);
}

public sealed class NbtByte(sbyte value) : NbtTag
{
    public sbyte Value { get; } = value;
    public override NbtType Type => NbtType.Byte;
    public override NbtTag Clone() => this;
    public override bool SameAs(NbtTag other) => other is NbtByte b && b.Value == Value;
}

public sealed class NbtShort(short value) : NbtTag
{
    public short Value { get; } = value;
    public override NbtType Type => NbtType.Short;
    public override NbtTag Clone() => this;
    public override bool SameAs(NbtTag other) => other is NbtShort b && b.Value == Value;
}

public sealed class NbtInt(int value) : NbtTag
{
    public int Value { get; } = value;
    public override NbtType Type => NbtType.Int;
    public override NbtTag Clone() => this;
    public override bool SameAs(NbtTag other) => other is NbtInt b && b.Value == Value;
}

public sealed class NbtLong(long value) : NbtTag
{
    public long Value { get; } = value;
    public override NbtType Type => NbtType.Long;
    public override NbtTag Clone() => this;
    public override bool SameAs(NbtTag other) => other is NbtLong b && b.Value == Value;
}

public sealed class NbtFloat(float value) : NbtTag
{
    public float Value { get; } = value;
    public override NbtType Type => NbtType.Float;
    public override NbtTag Clone() => this;
    public override bool SameAs(NbtTag other) => other is NbtFloat b && BitConverter.SingleToInt32Bits(b.Value) == BitConverter.SingleToInt32Bits(Value);
}

public sealed class NbtDouble(double value) : NbtTag
{
    public double Value { get; } = value;
    public override NbtType Type => NbtType.Double;
    public override NbtTag Clone() => this;
    public override bool SameAs(NbtTag other) => other is NbtDouble b && BitConverter.DoubleToInt64Bits(b.Value) == BitConverter.DoubleToInt64Bits(Value);
}

public sealed class NbtString(string value) : NbtTag
{
    public string Value { get; } = value;
    public override NbtType Type => NbtType.String;
    public override NbtTag Clone() => this;
    public override bool SameAs(NbtTag other) => other is NbtString b && b.Value == Value;
}

public sealed class NbtByteArray(byte[] value) : NbtTag
{
    public byte[] Value { get; } = value;
    public override NbtType Type => NbtType.ByteArray;
    public override NbtTag Clone() => new NbtByteArray([.. Value]);
    public override bool SameAs(NbtTag other) => other is NbtByteArray b && b.Value.AsSpan().SequenceEqual(Value);
}

public sealed class NbtIntArray(int[] value) : NbtTag
{
    public int[] Value { get; } = value;
    public override NbtType Type => NbtType.IntArray;
    public override NbtTag Clone() => new NbtIntArray([.. Value]);
    public override bool SameAs(NbtTag other) => other is NbtIntArray b && b.Value.AsSpan().SequenceEqual(Value);
}

public sealed class NbtLongArray(long[] value) : NbtTag
{
    public long[] Value { get; } = value;
    public override NbtType Type => NbtType.LongArray;
    public override NbtTag Clone() => new NbtLongArray([.. Value]);
    public override bool SameAs(NbtTag other) => other is NbtLongArray b && b.Value.AsSpan().SequenceEqual(Value);
}

/// <summary>A list of tags of one type (an empty list keeps the type it was written with).</summary>
public sealed class NbtList : NbtTag
{
    public NbtList(NbtType elementType, IEnumerable<NbtTag>? items = null)
    {
        ElementType = elementType;
        if (items is not null) Items.AddRange(items);
    }

    public NbtType ElementType { get; private set; }
    public List<NbtTag> Items { get; } = [];
    public override NbtType Type => NbtType.List;
    public int Count => Items.Count;
    public NbtTag this[int index] => Items[index];

    public void Add(NbtTag tag)
    {
        if (Items.Count == 0) ElementType = tag.Type;
        else if (tag.Type != ElementType) throw new InvalidDataException($"An NBT list of {ElementType} cannot hold a {tag.Type}.");
        Items.Add(tag);
    }

    public override NbtTag Clone() => new NbtList(ElementType, Items.Select(i => i.Clone()));

    public override bool SameAs(NbtTag other) =>
        other is NbtList b && b.Items.Count == Items.Count && Items.Zip(b.Items).All(p => p.First.SameAs(p.Second));
}

/// <summary>Named tags, kept in the order the file had them.</summary>
public sealed class NbtCompound : NbtTag
{
    private readonly List<KeyValuePair<string, NbtTag>> _entries = [];

    public override NbtType Type => NbtType.Compound;
    public int Count => _entries.Count;
    public IEnumerable<string> Names => _entries.Select(e => e.Key);
    public IEnumerable<KeyValuePair<string, NbtTag>> Entries => _entries;

    public NbtTag? this[string name]
    {
        get => Get(name);
        set { if (value is null) Remove(name); else Set(name, value); }
    }

    public NbtTag? Get(string name)
    {
        foreach (var entry in _entries)
            if (entry.Key == name) return entry.Value;
        return null;
    }

    public bool Has(string name) => Get(name) is not null;

    /// <summary>Replaces the tag in its place, or adds it at the end.</summary>
    public void Set(string name, NbtTag tag)
    {
        for (var i = 0; i < _entries.Count; i++)
        {
            if (_entries[i].Key != name) continue;
            _entries[i] = new(name, tag);
            return;
        }
        _entries.Add(new(name, tag));
    }

    public bool Remove(string name) => _entries.RemoveAll(e => e.Key == name) > 0;

    public override NbtTag Clone()
    {
        var copy = new NbtCompound();
        foreach (var (name, tag) in _entries) copy._entries.Add(new(name, tag.Clone()));
        return copy;
    }

    public NbtCompound CloneCompound() => (NbtCompound)Clone();

    public override bool SameAs(NbtTag other)
    {
        if (other is not NbtCompound b || b.Count != Count) return false;
        foreach (var (name, tag) in _entries)
            if (b.Get(name) is not { } theirs || !tag.SameAs(theirs)) return false;
        return true;
    }

    // Typed reads: absent (or of another kind) gives the fallback.
    public string? GetString(string name) => Get(name) is NbtString s ? s.Value : null;

    public NbtCompound? GetCompound(string name) => Get(name) as NbtCompound;

    public NbtList? GetList(string name) => Get(name) as NbtList;

    /// <summary>Any whole number tag (Byte, Short, Int, Long) as a long.</summary>
    public long? GetNumber(string name) => Get(name) switch
    {
        NbtByte b => b.Value,
        NbtShort s => s.Value,
        NbtInt i => i.Value,
        NbtLong l => l.Value,
        NbtFloat f => (long)f.Value,
        NbtDouble d => (long)d.Value,
        NbtString str when long.TryParse(str.Value, out var parsed) => parsed,
        _ => null,
    };

    public int GetInt(string name, int fallback = 0) => GetNumber(name) is { } n ? (int)n : fallback;

    public double? GetDecimal(string name) => Get(name) switch
    {
        NbtFloat f => f.Value,
        NbtDouble d => d.Value,
        NbtString s when double.TryParse(s.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) => v,
        _ => GetNumber(name),
    };

    public bool GetBool(string name) => GetNumber(name) is { } n && n != 0;

    // Typed writes that keep the tag type a file already uses for that name, so other mods read it as before.
    public void SetString(string name, string value) => Set(name, new NbtString(value));

    public void SetInt(string name, int value) => Set(name, Get(name) switch
    {
        NbtByte => new NbtByte((sbyte)value),
        NbtShort => new NbtShort((short)value),
        NbtLong => new NbtLong(value),
        NbtString => new NbtString(value.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        _ => new NbtInt(value),
    });

    public void SetLong(string name, long value) => Set(name, Get(name) switch
    {
        NbtInt => new NbtInt((int)value),
        NbtString => new NbtString(value.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        _ => new NbtLong(value),
    });

    public void SetBool(string name, bool value) => Set(name, new NbtByte(value ? (sbyte)1 : (sbyte)0));

    public void SetFloat(string name, float value) => Set(name, Get(name) is NbtDouble ? new NbtDouble(value) : new NbtFloat(value));
}

/// <summary>Reads and writes NBT files: gzipped (Minecraft's .dat) or raw.</summary>
public static class Nbt
{
    /// <summary>The root compound of a file; <paramref name="gzipped"/> says how it was stored.</summary>
    public static NbtCompound Read(ReadOnlySpan<byte> file, out bool gzipped, out string rootName)
    {
        gzipped = file.Length >= 2 && file[0] == 0x1F && file[1] == 0x8B;
        var raw = gzipped ? Gunzip(file) : file.ToArray();
        var reader = new Reader(raw);
        var type = (NbtType)reader.Byte();
        if (type != NbtType.Compound) throw new InvalidDataException("This is not an NBT file: it does not start with a compound.");
        rootName = reader.String();
        return (NbtCompound)reader.Payload(type, 0);
    }

    public static NbtCompound Read(ReadOnlySpan<byte> file) => Read(file, out _, out _);

    /// <summary>True when the bytes read as an NBT compound (gzipped or raw).</summary>
    public static bool TryRead(ReadOnlySpan<byte> file, out NbtCompound? root)
    {
        try { root = Read(file); return true; }
        catch (Exception e) when (e is InvalidDataException or IndexOutOfRangeException or ArgumentException or EndOfStreamException) { root = null; return false; }
    }

    public static byte[] Write(NbtCompound root, bool gzip, string rootName = "")
    {
        var raw = new MemoryStream();
        var writer = new Writer(raw);
        writer.Byte((byte)NbtType.Compound);
        writer.String(rootName);
        writer.Payload(root);
        if (!gzip) return raw.ToArray();
        var packed = new MemoryStream();
        using (var zip = new GZipStream(packed, CompressionLevel.Optimal, leaveOpen: true))
            zip.Write(raw.GetBuffer(), 0, (int)raw.Length);
        return packed.ToArray();
    }

    /// <summary>The tag alone, uncompressed: two tags are the same when these bytes are.</summary>
    public static byte[] Bytes(NbtTag tag)
    {
        var raw = new MemoryStream();
        var writer = new Writer(raw);
        writer.Byte((byte)tag.Type);
        writer.Payload(tag);
        return raw.ToArray();
    }

    /// <summary>A tag back from <see cref="Bytes"/>.</summary>
    public static NbtTag FromBytes(ReadOnlySpan<byte> bytes)
    {
        var reader = new Reader(bytes.ToArray());
        var type = (NbtType)reader.Byte();
        return reader.Payload(type, 0);
    }

    private static byte[] Gunzip(ReadOnlySpan<byte> file)
    {
        using var input = new MemoryStream(file.ToArray());
        using var zip = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        zip.CopyTo(output);
        return output.ToArray();
    }

    private sealed class Reader(byte[] data)
    {
        private int _pos;

        private ReadOnlySpan<byte> Take(int n)
        {
            if (n < 0 || _pos + n > data.Length) throw new InvalidDataException("The NBT data ends early.");
            var span = data.AsSpan(_pos, n);
            _pos += n;
            return span;
        }

        public byte Byte() => Take(1)[0];

        public string String()
        {
            var length = BinaryPrimitives.ReadUInt16BigEndian(Take(2));
            return ModifiedUtf8.Decode(Take(length));
        }

        public NbtTag Payload(NbtType type, int depth)
        {
            if (depth > 512) throw new InvalidDataException("The NBT data nests too deeply.");
            switch (type)
            {
                case NbtType.Byte: return new NbtByte((sbyte)Byte());
                case NbtType.Short: return new NbtShort(BinaryPrimitives.ReadInt16BigEndian(Take(2)));
                case NbtType.Int: return new NbtInt(BinaryPrimitives.ReadInt32BigEndian(Take(4)));
                case NbtType.Long: return new NbtLong(BinaryPrimitives.ReadInt64BigEndian(Take(8)));
                case NbtType.Float: return new NbtFloat(BinaryPrimitives.ReadSingleBigEndian(Take(4)));
                case NbtType.Double: return new NbtDouble(BinaryPrimitives.ReadDoubleBigEndian(Take(8)));
                case NbtType.ByteArray: return new NbtByteArray(Take(Count()).ToArray());
                case NbtType.String: return new NbtString(String());
                case NbtType.List:
                {
                    var element = (NbtType)Byte();
                    var count = Count();
                    var list = new NbtList(element);
                    for (var i = 0; i < count; i++) list.Items.Add(Payload(element, depth + 1));
                    return list;
                }
                case NbtType.Compound:
                {
                    var compound = new NbtCompound();
                    while (true)
                    {
                        var inner = (NbtType)Byte();
                        if (inner == NbtType.End) return compound;
                        var name = String();
                        compound.Set(name, Payload(inner, depth + 1));
                    }
                }
                case NbtType.IntArray:
                {
                    var count = Count();
                    var span = Take(checked(count * 4));
                    var values = new int[count];
                    for (var i = 0; i < count; i++) values[i] = BinaryPrimitives.ReadInt32BigEndian(span[(i * 4)..]);
                    return new NbtIntArray(values);
                }
                case NbtType.LongArray:
                {
                    var count = Count();
                    var span = Take(checked(count * 8));
                    var values = new long[count];
                    for (var i = 0; i < count; i++) values[i] = BinaryPrimitives.ReadInt64BigEndian(span[(i * 8)..]);
                    return new NbtLongArray(values);
                }
                default: throw new InvalidDataException($"Unknown NBT tag type {(byte)type}.");
            }
        }

        private int Count()
        {
            var n = BinaryPrimitives.ReadInt32BigEndian(Take(4));
            if (n < 0) throw new InvalidDataException("An NBT length is negative.");
            return n;
        }
    }

    private sealed class Writer(Stream output)
    {
        private readonly byte[] _buffer = new byte[8];

        public void Byte(byte value) => output.WriteByte(value);

        public void String(string value)
        {
            var bytes = ModifiedUtf8.Encode(value);
            if (bytes.Length > ushort.MaxValue) throw new InvalidDataException("An NBT string is too long.");
            BinaryPrimitives.WriteUInt16BigEndian(_buffer, (ushort)bytes.Length);
            output.Write(_buffer, 0, 2);
            output.Write(bytes);
        }

        private void Int(int value)
        {
            BinaryPrimitives.WriteInt32BigEndian(_buffer, value);
            output.Write(_buffer, 0, 4);
        }

        private void Long(long value)
        {
            BinaryPrimitives.WriteInt64BigEndian(_buffer, value);
            output.Write(_buffer, 0, 8);
        }

        public void Payload(NbtTag tag)
        {
            switch (tag)
            {
                case NbtByte b: Byte((byte)b.Value); break;
                case NbtShort s: BinaryPrimitives.WriteInt16BigEndian(_buffer, s.Value); output.Write(_buffer, 0, 2); break;
                case NbtInt i: Int(i.Value); break;
                case NbtLong l: Long(l.Value); break;
                case NbtFloat f: BinaryPrimitives.WriteSingleBigEndian(_buffer, f.Value); output.Write(_buffer, 0, 4); break;
                case NbtDouble d: BinaryPrimitives.WriteDoubleBigEndian(_buffer, d.Value); output.Write(_buffer, 0, 8); break;
                case NbtByteArray a: Int(a.Value.Length); output.Write(a.Value); break;
                case NbtString str: String(str.Value); break;
                case NbtList list:
                    Byte((byte)(list.Count == 0 && list.ElementType == NbtType.End ? NbtType.End : list.ElementType));
                    Int(list.Count);
                    foreach (var item in list.Items) Payload(item);
                    break;
                case NbtCompound c:
                    foreach (var (name, inner) in c.Entries)
                    {
                        Byte((byte)inner.Type);
                        String(name);
                        Payload(inner);
                    }
                    Byte((byte)NbtType.End);
                    break;
                case NbtIntArray ia: Int(ia.Value.Length); foreach (var v in ia.Value) Int(v); break;
                case NbtLongArray la: Int(la.Value.Length); foreach (var v in la.Value) Long(v); break;
                default: throw new InvalidDataException($"Cannot write NBT tag {tag.GetType().Name}.");
            }
        }
    }
}

/// <summary>Java's "modified UTF-8", which NBT strings use: NUL as two bytes, and characters
/// outside the BMP as two three-byte surrogates.</summary>
internal static class ModifiedUtf8
{
    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        var text = new StringBuilder(bytes.Length);
        for (var i = 0; i < bytes.Length;)
        {
            var b = bytes[i];
            if (b < 0x80) { text.Append((char)b); i++; }
            else if ((b & 0xE0) == 0xC0 && i + 1 < bytes.Length)
            {
                text.Append((char)(((b & 0x1F) << 6) | (bytes[i + 1] & 0x3F)));
                i += 2;
            }
            else if ((b & 0xF0) == 0xE0 && i + 2 < bytes.Length)
            {
                text.Append((char)(((b & 0x0F) << 12) | ((bytes[i + 1] & 0x3F) << 6) | (bytes[i + 2] & 0x3F)));
                i += 3;
            }
            else
            {
                // Plain UTF-8 four-byte sequences (not Java's, but written by some tools): read as UTF-8.
                var length = (b & 0xF8) == 0xF0 ? 4 : 1;
                text.Append(Encoding.UTF8.GetString(bytes.Slice(i, Math.Min(length, bytes.Length - i))));
                i += length;
            }
        }
        return text.ToString();
    }

    public static byte[] Encode(string value)
    {
        var output = new List<byte>(value.Length);
        foreach (var c in value)
        {
            if (c is >= '\u0001' and <= '\u007F') output.Add((byte)c);
            else if (c <= '߿')
            {
                output.Add((byte)(0xC0 | (c >> 6)));
                output.Add((byte)(0x80 | (c & 0x3F)));
            }
            else
            {
                output.Add((byte)(0xE0 | (c >> 12)));
                output.Add((byte)(0x80 | ((c >> 6) & 0x3F)));
                output.Add((byte)(0x80 | (c & 0x3F)));
            }
        }
        return [.. output];
    }
}
