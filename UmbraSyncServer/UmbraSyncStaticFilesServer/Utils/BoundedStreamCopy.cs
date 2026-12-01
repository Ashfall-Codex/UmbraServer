using System.Buffers;

namespace MareSynchronosStaticFilesServer.Utils;

public static class BoundedStreamCopy
{
    private const int BufferSize = 65536;

    public sealed class LimitExceededException : Exception
    {
        public LimitExceededException(long limitBytes)
            : base("Decompressed size exceeds the configured limit")
        {
            LimitBytes = limitBytes;
        }

        public long LimitBytes { get; }
    }

    public static long ToByteLimit(int limitMiB)
        => limitMiB <= 0 ? long.MaxValue : limitMiB * 1024L * 1024L;

    public static async Task<long> CopyAsync(Stream source, Stream destination, long maxBytes, CancellationToken ct)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
            {
                if (read > maxBytes - total)
                    throw new LimitExceededException(maxBytes);

                await destination.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                total += read;
            }

            return total;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public static byte[] ReadToArray(Stream source, long maxBytes, CancellationToken ct)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            using var output = new MemoryStream();
            while (true)
            {
                ct.ThrowIfCancellationRequested();

                int read = source.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                    break;

                if (read > maxBytes - output.Length)
                    throw new LimitExceededException(maxBytes);

                output.Write(buffer, 0, read);
            }

            return output.ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
