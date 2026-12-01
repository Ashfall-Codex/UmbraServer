using System.Collections.Concurrent;
using System.Security.Cryptography;
using MareSynchronosShared.Models;
using MessagePack;

#nullable enable

namespace MareSynchronosServer.Utils;

public static class HousingSharePayloadValidator
{
    private const byte PayloadVersionFileTransfer = 1;
    private const int NonceLength = 12;
    private const int TagLength = 16;
    private const int MaxSaltLength = 64;
    private const int MaxCipherLength = 16 * 1024 * 1024;
    private const int MaxEntries = 50_000;
    private const int MaxGamePathLength = 260;
    private const int MaxCachedVerdicts = 100_000;
    private const string HousingCommonPrefix = "bgcommon/hou/";
    private const string HousingZonePrefix = "bg/ffxiv/";
    private const string HousingZoneSegment = "/hou/";
    private static readonly string[] AllowedExtensions = [".mdl", ".tex", ".mtrl", ".sgb", ".lgb"];
    private static readonly char[] ForbiddenChars = ['\\', ':', '*', '?', '"', '<', '>', '|'];
    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };
    private static readonly MessagePackSerializerOptions UntrustedPayloadOptions =
        MessagePackSerializerOptions.Standard.WithSecurity(MessagePackSecurity.UntrustedData);
    private static readonly ConcurrentDictionary<Guid, (long Stamp, bool Valid)> Verdicts = new();

    public static bool IsValid(HousingShare share)
    {
        long stamp = (share.UpdatedUtc ?? share.CreatedUtc).Ticks;
        if (Verdicts.TryGetValue(share.Id, out var cached) && cached.Stamp == stamp)
            return cached.Valid;

        bool valid = IsValid(share.Id, share.CipherData, share.Nonce, share.Salt, share.Tag, tolerateForeignPaths: true);
        if (Verdicts.Count >= MaxCachedVerdicts)
            Verdicts.Clear();
        Verdicts[share.Id] = (stamp, valid);
        return valid;
    }

    public static bool IsValid(Guid shareId, byte[]? cipher, byte[]? nonce, byte[]? salt, byte[]? tag, bool tolerateForeignPaths = false)
    {
        if (cipher == null || nonce == null || salt == null || tag == null)
            return false;
        if (cipher.Length < 2 || cipher.Length > MaxCipherLength)
            return false;
        if (nonce.Length != NonceLength || tag.Length != TagLength)
            return false;
        if (salt.Length == 0 || salt.Length > MaxSaltLength)
            return false;

        byte[] plaintext = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(DeriveKey(shareId, salt), TagLength);
            aes.Decrypt(nonce, cipher, tag, plaintext);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return false;
        }

        if (plaintext[0] != PayloadVersionFileTransfer)
            return false;

        Dictionary<string, string>? map;
        try
        {
            var payloadBody = new ReadOnlyMemory<byte>(plaintext, 1, plaintext.Length - 1);
            var header = new MessagePackReader(payloadBody);
            if (header.TryReadNil() || !header.TryReadMapHeader(out int count) || count <= 0 || count > MaxEntries)
                return false;

            map = MessagePackSerializer.Deserialize<Dictionary<string, string>>(payloadBody, UntrustedPayloadOptions);
        }
        catch (Exception ex) when (ex is MessagePackSerializationException or EndOfStreamException or OverflowException)
        {
            return false;
        }

        if (map == null || map.Count == 0 || map.Count > MaxEntries)
            return false;

        int housingEntries = 0;
        foreach (var (gamePath, hash) in map)
        {
            if (!IsValidFileHash(hash) || !IsStructurallySafe(gamePath))
                return false;

            if (IsHousingAsset(gamePath))
            {
                housingEntries++;
                continue;
            }

            if (!tolerateForeignPaths)
                return false;
        }

        return housingEntries > 0;
    }

    public static bool IsSafeGamePath(string? gamePath)
        => IsStructurallySafe(gamePath) && IsHousingAsset(gamePath!);

    private static bool IsStructurallySafe(string? gamePath)
    {
        if (string.IsNullOrWhiteSpace(gamePath) || gamePath.Length > MaxGamePathLength)
            return false;

        foreach (char c in gamePath)
        {
            if (c < 0x20 || c > 0x7E || Array.IndexOf(ForbiddenChars, c) >= 0)
                return false;
        }

        foreach (string segment in gamePath.Split('/'))
        {
            if (segment.Length == 0)
                return false;
            if (segment[0] == '.' || segment[0] == ' ')
                return false;
            if (segment[^1] == '.' || segment[^1] == ' ')
                return false;
            if (IsReservedDeviceName(segment))
                return false;
        }

        return true;
    }

    private static bool IsReservedDeviceName(string segment)
    {
        int dot = segment.IndexOf('.');
        string stem = (dot < 0 ? segment : segment[..dot]).TrimEnd(' ');
        return ReservedDeviceNames.Contains(stem);
    }

    private static bool IsHousingAsset(string gamePath)
    {
        bool housing = gamePath.StartsWith(HousingCommonPrefix, StringComparison.OrdinalIgnoreCase)
            || (gamePath.StartsWith(HousingZonePrefix, StringComparison.OrdinalIgnoreCase)
                && gamePath.Contains(HousingZoneSegment, StringComparison.OrdinalIgnoreCase));
        if (!housing)
            return false;

        foreach (string ext in AllowedExtensions)
        {
            if (gamePath.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static bool IsValidFileHash(string? hash)
    {
        if (hash == null || (hash.Length != 40 && hash.Length != 64))
            return false;

        foreach (char c in hash)
        {
            if (!char.IsAsciiHexDigit(c))
                return false;
        }
        return true;
    }

    private static byte[] DeriveKey(Guid shareId, byte[] salt)
    {
        byte[] shareBytes = shareId.ToByteArray();
        byte[] material = new byte[shareBytes.Length + salt.Length];
        Buffer.BlockCopy(shareBytes, 0, material, 0, shareBytes.Length);
        Buffer.BlockCopy(salt, 0, material, shareBytes.Length, salt.Length);
        return SHA256.HashData(material);
    }
}
