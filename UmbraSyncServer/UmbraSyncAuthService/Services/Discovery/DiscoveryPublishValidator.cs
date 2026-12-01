using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MareSynchronosAuthService.Services.Discovery;

public static class DiscoveryPublishValidator
{
    public const int HashLength = 64;
    public const int MaxTokenLength = 64;
    private const int MaxSaltBytes = 96;
    private const int MaxRawNameLength = 64;
    private const int MaxDisplayNameLength = 21;
    private const int MinNamePartLength = 2;
    private const int MaxNamePartLength = 15;
    private const int MaxWorldId = 9999;
    private const int MaxWorldDigits = 4;
    private const int Sha256Bytes = 32;

    public static bool IsWellFormedHash(string? hash)
    {
        if (hash is not { Length: HashLength }) return false;
        foreach (char c in hash)
        {
            if (!char.IsAsciiHexDigitUpper(c)) return false;
        }

        return true;
    }

    public static string? SanitizeDisplayName(string? raw)
    {
        if (string.IsNullOrEmpty(raw) || raw.Length > MaxDisplayNameLength) return null;
        int space = raw.IndexOf(' ');
        if (space < 0 || space != raw.LastIndexOf(' ')) return null;
        return IsNamePart(raw.AsSpan(0, space)) && IsNamePart(raw.AsSpan(space + 1)) ? raw : null;
    }

    private static bool IsNamePart(ReadOnlySpan<char> part)
    {
        if (part.Length < MinNamePartLength || part.Length > MaxNamePartLength) return false;
        foreach (char c in part)
        {
            if (!char.IsAsciiLetter(c) && c != '\'' && c != '-') return false;
        }

        return true;
    }

    public static string SaltHex(string? saltB64)
    {
        if (string.IsNullOrEmpty(saltB64)) return string.Empty;
        Span<byte> buffer = stackalloc byte[MaxSaltBytes];
        if (!Convert.TryFromBase64String(saltB64, buffer, out int length) || length == 0) return string.Empty;
        return Convert.ToHexString(buffer[..length]);
    }

    public static bool TryBindToCharacter(string? characterName, string saltHex, string? charaIdent, out string expectedHash)
    {
        expectedHash = string.Empty;
        if (string.IsNullOrEmpty(characterName) || characterName.Length > MaxRawNameLength) return false;
        if (string.IsNullOrEmpty(saltHex)) return false;
        if (charaIdent is not { Length: HashLength }) return false;
        foreach (char c in charaIdent)
        {
            if (!char.IsAsciiHexDigit(c)) return false;
        }

        byte[] ident = Convert.FromHexString(charaIdent);
        int nameBytes = Encoding.UTF8.GetByteCount(characterName);
        Span<byte> buffer = stackalloc byte[nameBytes + MaxWorldDigits];
        Encoding.UTF8.GetBytes(characterName, buffer);
        Span<byte> digest = stackalloc byte[Sha256Bytes];

        for (int world = 0; world <= MaxWorldId; world++)
        {
            if (!Utf8Formatter.TryFormat(world, buffer[nameBytes..], out int digits)) return false;
            SHA256.HashData(buffer[..(nameBytes + digits)], digest);
            if (!digest.SequenceEqual(ident)) continue;

            string salted = saltHex + characterName + world.ToString(CultureInfo.InvariantCulture);
            expectedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(salted)));
            return true;
        }

        return false;
    }
}
