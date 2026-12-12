using System.Security.Cryptography;
using ARTimes.Site;

namespace ARTimes.Tests.Site;

/// <summary>
/// Stands in for DPAPI, which runs on Windows only: the bytes are scrambled (no
/// plain text on disk) behind their hash (a byte changed and nothing reads).
/// </summary>
public sealed class TestProtection : IRecordProtection
{
    private const byte Mask = 0x5A;

    public byte[] Protect(byte[] plain)
        => [.. SHA256.HashData(plain), .. plain.Select(b => (byte)(b ^ Mask))];

    public byte[]? Unprotect(byte[] data)
    {
        if (data.Length < 32) return null;
        byte[] plain = [.. data.Skip(32).Select(b => (byte)(b ^ Mask))];
        return SHA256.HashData(plain).AsSpan().SequenceEqual(data.AsSpan(0, 32)) ? plain : null;
    }
}
