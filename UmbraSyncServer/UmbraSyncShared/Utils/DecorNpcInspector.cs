using System.Runtime.InteropServices;
using System.Security.Cryptography;
using MessagePack;

namespace MareSynchronosShared.Utils;

public enum DecorNpcStatus
{
    Valid,
    Unreadable,
    TooMany,
}

[StructLayout(LayoutKind.Auto)]
public readonly record struct DecorNpcInspection(DecorNpcStatus Status, int Count);

public static class DecorNpcInspector
{
    public const byte ContentVersion = 1;
    public const int BlockFormatVersion = 1;
    public const int MaxNpcs = 16;
    public const int MaxBlockBytes = 4 * 1024 * 1024;

    private const int BlockKey = 7;

    private static readonly DecorNpcInspection None = new(DecorNpcStatus.Valid, 0);
    private static readonly DecorNpcInspection Unreadable = new(DecorNpcStatus.Unreadable, 0);

    public static DecorNpcInspection Inspect(ReadOnlyMemory<byte> content)
    {
        if (content.Length < 2 || content.Span[0] != ContentVersion) return None;

        var reader = new MessagePackReader(content[1..]);
        if (!TryMoveToBlock(ref reader)) return None;

        try
        {
            if (reader.TryReadNil()) return None;
            var block = reader.ReadBytes();
            if (block is not { Length: > 0 and <= MaxBlockBytes }) return Unreadable;

            var blockReader = new MessagePackReader(block.Value);
            return ReadBlock(ref blockReader);
        }
        catch (Exception ex) when (IsMalformed(ex))
        {
            return Unreadable;
        }
    }

    public static string ComputeContentHash(byte[] content) => Convert.ToHexString(SHA256.HashData(content ?? []));

    private static bool TryMoveToBlock(ref MessagePackReader reader)
    {
        try
        {
            MessagePackSecurity.UntrustedData.DepthStep(ref reader);
            if (reader.TryReadNil() || reader.ReadArrayHeader() <= BlockKey) return false;
            for (int key = 0; key < BlockKey; key++)
                reader.Skip();
            return !reader.End;
        }
        catch (Exception ex) when (IsMalformed(ex))
        {
            return false;
        }
    }

    private static DecorNpcInspection ReadBlock(ref MessagePackReader reader)
    {
        MessagePackSecurity.UntrustedData.DepthStep(ref reader);
        int fields = reader.ReadArrayHeader();
        if (fields < 2 || reader.ReadInt32() != BlockFormatVersion) return Unreadable;

        MessagePackSecurity.UntrustedData.DepthStep(ref reader);
        int count = reader.ReadArrayHeader();
        if (count > MaxNpcs) return new DecorNpcInspection(DecorNpcStatus.TooMany, count);
        for (int i = 0; i < count; i++)
        {
            if (reader.NextMessagePackType is not (MessagePackType.String or MessagePackType.Nil)) return Unreadable;
            reader.Skip();
        }
        reader.Depth--;

        if (fields > 2) reader.ReadInt64();
        if (fields > 3) reader.ReadInt32();
        for (int key = 4; key < fields; key++)
            reader.Skip();
        return new DecorNpcInspection(DecorNpcStatus.Valid, count);
    }

    private static bool IsMalformed(Exception ex)
        => ex is MessagePackSerializationException or EndOfStreamException or OverflowException or InsufficientExecutionStackException;
}
