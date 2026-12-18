using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace PKForge.Domain.PokeldnOnline;

/// <summary>
/// BIP-340 Schnorr signatures over secp256k1: the signature every Nostr event carries (NIP-01), so pokeldn's online
/// partner believes an event PKForge publishes. Written from the BIP's own description, in affine coordinates over
/// <see cref="BigInteger"/>: PKForge signs about one event a second.
/// </summary>
public static class Schnorr
{
    private static readonly BigInteger P = BigInteger.Parse("0FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFEFFFFFC2F", System.Globalization.NumberStyles.HexNumber);
    public static readonly BigInteger N = BigInteger.Parse("0FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFEBAAEDCE6AF48A03BBFD25E8CD0364141", System.Globalization.NumberStyles.HexNumber);
    private static readonly (BigInteger X, BigInteger Y) G = (
        BigInteger.Parse("079BE667EF9DCBBAC55A06295CE870B07029BFCDB2DCE28D959F2815B16F81798", System.Globalization.NumberStyles.HexNumber),
        BigInteger.Parse("0483ADA7726A3C4655DA4FBFC0E1108A8FD17B448A68554199C47D08FFB10D4B8", System.Globalization.NumberStyles.HexNumber));

    /// <summary>A new secret key, 32 bytes in 1..n−1.</summary>
    public static byte[] NewSecret()
    {
        while (true)
        {
            var secret = RandomNumberGenerator.GetBytes(32);
            var d = Int(secret);
            if (d > 0 && d < N) return secret;
        }
    }

    /// <summary>The x-only public key of <paramref name="secret"/> (32 bytes).</summary>
    public static byte[] PublicKey(byte[] secret) => Bytes(Multiply(G, Int(secret))!.Value.X);

    /// <summary>Signs a 32-byte message; <paramref name="aux"/> is 32 bytes of fresh randomness (random when null).</summary>
    public static byte[] Sign(byte[] secret, byte[] message, byte[]? aux = null)
    {
        aux ??= RandomNumberGenerator.GetBytes(32);
        var d0 = Int(secret);
        if (d0 <= 0 || d0 >= N) throw new ArgumentException("The secret key is out of range.", nameof(secret));
        var point = Multiply(G, d0)!.Value;
        var d = point.Y.IsEven ? d0 : N - d0;
        var t = Bytes(d ^ Int(Tagged("BIP0340/aux", aux)));
        var k0 = Int(Tagged("BIP0340/nonce", [.. t, .. Bytes(point.X), .. message])) % N;
        if (k0 == 0) throw new CryptographicException("The nonce came out zero.");
        var r = Multiply(G, k0)!.Value;
        var k = r.Y.IsEven ? k0 : N - k0;
        var e = Int(Tagged("BIP0340/challenge", [.. Bytes(r.X), .. Bytes(point.X), .. message])) % N;
        return [.. Bytes(r.X), .. Bytes((k + e * d) % N)];
    }

    /// <summary>Whether <paramref name="signature"/> is <paramref name="publicKey"/>'s over <paramref name="message"/>.</summary>
    public static bool Verify(byte[] publicKey, byte[] message, byte[] signature)
    {
        if (publicKey.Length != 32 || signature.Length != 64) return false;
        if (LiftX(Int(publicKey)) is not { } point) return false;
        var r = Int(signature[..32]);
        var s = Int(signature[32..]);
        if (r >= P || s >= N) return false;
        var e = Int(Tagged("BIP0340/challenge", [.. signature[..32], .. publicKey, .. message])) % N;
        var sum = Add(Multiply(G, s), Multiply(point, N - e));
        return sum is { } R && R.Y.IsEven && R.X == r;
    }

    /// <summary>SHA-256(SHA-256(tag) ‖ SHA-256(tag) ‖ data).</summary>
    public static byte[] Tagged(string tag, byte[] data)
    {
        var t = SHA256.HashData(Encoding.UTF8.GetBytes(tag));
        return SHA256.HashData([.. t, .. t, .. data]);
    }

    private static (BigInteger X, BigInteger Y)? LiftX(BigInteger x)
    {
        if (x >= P) return null;
        var c = (BigInteger.ModPow(x, 3, P) + 7) % P;
        var y = BigInteger.ModPow(c, (P + 1) / 4, P);
        if (BigInteger.ModPow(y, 2, P) != c) return null;
        return (x, y.IsEven ? y : P - y);
    }

    private static (BigInteger X, BigInteger Y)? Add((BigInteger X, BigInteger Y)? a, (BigInteger X, BigInteger Y)? b)
    {
        if (a is not { } p) return b;
        if (b is not { } q) return a;
        if (p.X == q.X && p.Y != q.Y) return null;
        var slope = p.X == q.X && p.Y == q.Y
            ? 3 * p.X * p.X * Inverse(2 * p.Y) % P
            : (q.Y - p.Y) * Inverse(q.X - p.X) % P;
        var x = Mod(slope * slope - p.X - q.X);
        return (x, Mod(slope * (p.X - x) - p.Y));
    }

    private static (BigInteger X, BigInteger Y)? Multiply((BigInteger X, BigInteger Y)? point, BigInteger n)
    {
        (BigInteger X, BigInteger Y)? result = null;
        var addend = point;
        for (; n > 0; n >>= 1)
        {
            if (!n.IsEven) result = Add(result, addend);
            addend = Add(addend, addend);
        }
        return result;
    }

    private static BigInteger Inverse(BigInteger value) => BigInteger.ModPow(Mod(value), P - 2, P);

    private static BigInteger Mod(BigInteger value) => (value % P + P) % P;

    internal static BigInteger Int(ReadOnlySpan<byte> bigEndian) => new(bigEndian, isUnsigned: true, isBigEndian: true);

    internal static byte[] Bytes(BigInteger value)
    {
        var raw = value.ToByteArray(isUnsigned: true, isBigEndian: true);
        if (raw.Length == 32) return raw;
        var padded = new byte[32];
        raw.CopyTo(padded, 32 - raw.Length);
        return padded;
    }
}

/// <summary>X25519 key agreement (RFC 7748): the pair key two partners share. The Montgomery ladder over
/// <see cref="BigInteger"/>; one agreement a pairing.</summary>
public static class X25519
{
    private static readonly BigInteger P = BigInteger.Pow(2, 255) - 19;
    private static readonly byte[] BasePoint = [9, .. new byte[31]];

    /// <summary>A new private key and its public key, 32 bytes each.</summary>
    public static (byte[] Private, byte[] Public) NewKeyPair()
    {
        var secret = RandomNumberGenerator.GetBytes(32);
        return (secret, Agree(secret, BasePoint));
    }

    /// <summary>The shared secret of <paramref name="secret"/> and the other side's <paramref name="publicKey"/>; refused when it is all zero.</summary>
    public static byte[] Agree(byte[] secret, byte[] publicKey)
    {
        if (secret.Length != 32 || publicKey.Length != 32) throw new ArgumentException("X25519 keys are 32 bytes.");
        var k = secret.ToArray();
        k[0] &= 248;
        k[31] &= 127;
        k[31] |= 64;
        var u = publicKey.ToArray();
        u[31] &= 127;
        var scalar = new BigInteger(k, isUnsigned: true);
        var x1 = new BigInteger(u, isUnsigned: true) % P;
        BigInteger x2 = 1, z2 = 0, x3 = x1, z3 = 1;
        var swap = 0;
        for (var t = 254; t >= 0; t--)
        {
            var bit = (int)((scalar >> t) & 1);
            swap ^= bit;
            if (swap == 1) { (x2, x3) = (x3, x2); (z2, z3) = (z3, z2); }
            swap = bit;
            var a = (x2 + z2) % P;
            var aa = a * a % P;
            var b = (x2 - z2 + P) % P;
            var bb = b * b % P;
            var e = (aa - bb + P) % P;
            var c = (x3 + z3) % P;
            var d = (x3 - z3 + P) % P;
            var da = d * a % P;
            var cb = c * b % P;
            x3 = BigInteger.ModPow(da + cb, 2, P);
            z3 = x1 * BigInteger.ModPow((da - cb + P) % P, 2, P) % P;
            x2 = aa * bb % P;
            z2 = e * ((aa + 121665 * e) % P) % P;
        }
        if (swap == 1) { (x2, x3) = (x3, x2); (z2, z3) = (z3, z2); }
        var result = x2 * BigInteger.ModPow(z2, P - 2, P) % P;
        var bytes = new byte[32];
        result.ToByteArray(isUnsigned: true).CopyTo(bytes, 0);
        if (bytes.All(b => b == 0)) throw new CryptographicException("The other side's key gives no shared secret.");
        return bytes;
    }
}
