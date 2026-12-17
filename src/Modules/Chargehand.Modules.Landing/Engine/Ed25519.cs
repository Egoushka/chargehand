using System.Numerics;
using System.Security.Cryptography;

namespace Chargehand.Modules.Landing.Engine;

/// <summary>Ed25519 signature verification (RFC 8032). .NET 10 does not expose Ed25519 sign/verify directly; a proof record is only
/// trusted when the dispatcher's key signed its raw body, so verify here without a new package or an openssl child process.</summary>
internal static class Ed25519
{
    private static readonly BigInteger P = BigInteger.Pow(2, 255) - 19;
    private static readonly BigInteger L = BigInteger.Pow(2, 252) + BigInteger.Parse("27742317777372353535851937790883648493", System.Globalization.CultureInfo.InvariantCulture);
    private static readonly BigInteger D = Mod(-121665 * ModInverse(121666));
    private static readonly BigInteger I = BigInteger.ModPow(2, (P - 1) / 4, P);

    private static readonly BigInteger By = ParseLe(Convert.FromHexString("5866666666666666666666666666666666666666666666666666666666666666"));
    private static readonly BigInteger Bx = ParseLe(Convert.FromHexString("1ad5258f602d56c9b2a7259560c72c695cdcd6fd31e2a4c0fe536ecdd3366921"));
    private static readonly Point B = new(Bx, By, BigInteger.One, Mod(Bx * By));
    private static readonly Point Identity = new(BigInteger.Zero, BigInteger.One, BigInteger.One, BigInteger.Zero);

    public static bool Verify(ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature)
    {
        if (publicKey.Length != 32 || signature.Length != 64)
            return false;
        try
        {
            var s = ParseLe(signature[32..]);
            if (s >= L)
                return false;
            if (!TryDecode(signature[..32], out var r) || !TryDecode(publicKey, out var a))
                return false;
            var h = SHA512.HashData([.. signature[..32], .. publicKey, .. message]);
            var k = Mod(ParseLe(h), L);
            var lhs = ScalarMult(B, s);
            var rhs = Add(r, ScalarMult(a, k));
            return Encode(lhs).SequenceEqual(Encode(rhs));
        }
        catch (Exception e) when (e is ArithmeticException or FormatException or ArgumentException)
        {
            return false;
        }
    }

    private static bool TryDecode(ReadOnlySpan<byte> bytes, out Point point)
    {
        point = Identity;
        var raw = bytes.ToArray();
        var sign = (raw[31] & 0x80) != 0;
        raw[31] &= 0x7f;
        var y = ParseLe(raw);
        if (y >= P)
            return false;
        var y2 = Mod(y * y);
        var x2 = Mod((y2 - 1) * ModInverse(Mod(D * y2 + 1)));
        var x = BigInteger.ModPow(x2, (P + 3) / 8, P);
        if (Mod(x * x) != x2)
            x = Mod(x * I);
        if (Mod(x * x) != x2)
            return false;
        if (x.IsZero && sign)
            return false;
        if ((x & 1) != (sign ? 1 : 0))
            x = Mod(-x);
        point = new Point(x, y, BigInteger.One, Mod(x * y));
        return true;
    }

    private static Point Add(Point p1, Point p2)
    {
        var a = Mod((p1.Y - p1.X) * (p2.Y - p2.X));
        var b = Mod((p1.Y + p1.X) * (p2.Y + p2.X));
        var c = Mod(p1.T * 2 * D * p2.T);
        var d = Mod(p1.Z * 2 * p2.Z);
        var e = Mod(b - a);
        var f = Mod(d - c);
        var g = Mod(d + c);
        var h = Mod(b + a);
        return new Point(Mod(e * f), Mod(g * h), Mod(f * g), Mod(e * h));
    }

    private static Point ScalarMult(Point point, BigInteger scalar)
    {
        var result = Identity;
        var addend = point;
        while (scalar > 0)
        {
            if (!scalar.IsEven)
                result = Add(result, addend);
            addend = Add(addend, addend);
            scalar >>= 1;
        }
        return result;
    }

    private static byte[] Encode(Point point)
    {
        var zInv = ModInverse(point.Z);
        var x = Mod(point.X * zInv);
        var y = Mod(point.Y * zInv);
        var bytes = new byte[32];
        var value = y;
        for (var i = 0; i < 32; i++)
        {
            bytes[i] = (byte)(value & 0xff);
            value >>= 8;
        }
        if (!x.IsEven)
            bytes[31] |= 0x80;
        return bytes;
    }

    private static BigInteger ParseLe(ReadOnlySpan<byte> bytes) => new(bytes, isUnsigned: true, isBigEndian: false);

    private static BigInteger Mod(BigInteger value, BigInteger? modulus = null)
    {
        var m = modulus ?? P;
        value %= m;
        if (value < 0)
            value += m;
        return value;
    }

    private static BigInteger ModInverse(BigInteger value) => ModPow(Mod(value), P - 2, P);

    private static BigInteger ModPow(BigInteger value, BigInteger exponent, BigInteger modulus)
    {
        var result = BigInteger.One;
        var b = Mod(value, modulus);
        var e = exponent;
        while (e > 0)
        {
            if (!e.IsEven)
                result = result * b % modulus;
            b = b * b % modulus;
            e >>= 1;
        }
        return result;
    }

    private readonly record struct Point(BigInteger X, BigInteger Y, BigInteger Z, BigInteger T);
}
