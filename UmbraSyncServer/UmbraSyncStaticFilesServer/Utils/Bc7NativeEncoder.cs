#nullable enable
using System.Runtime.InteropServices;

namespace MareSynchronosStaticFilesServer.Utils;

public sealed class Bc7NativeEncoderException : Exception
{
    public Bc7NativeEncoderException(string message) : base(message)
    {
    }
}

// Encodeur BC7 natif (UmbraBc7Native, noyaux SIMD d'Intel). La bibliothèque n'est livrée que pour les RID
// présents dans native/ : ailleurs, TryLoad renvoie false et le worker garde BCnEncoder.Net.
public static partial class Bc7NativeEncoder
{
    // L'en-tête .tex n'a que 13 emplacements de surface.
    private const int MaxMipCount = 13;
    private const uint AbiVersion = 1;
    private const string LibraryName = "umbra_bc7";

    private static readonly Lazy<string?> _loadError = new(ProbeLibrary);

    public static bool TryLoad(out string? error)
    {
        error = _loadError.Value;
        return error == null;
    }

    // bgra : width * height texels sur 4 octets, dans l'ordre du .tex. Renvoie les mips du plus grand au plus petit.
    public static unsafe ReadOnlyMemory<byte>[] EncodeMips(ReadOnlySpan<byte> bgra, int width, int height, bool ignoreAlpha, int maxThreads)
    {
        int mipCount = Math.Min(MaxMipCount, int.Log2(Math.Max(width, height)) + 1);
        var sizes = new int[mipCount];
        for (int i = 0; i < mipCount; i++)
        {
            sizes[i] = BlockCount(width >> i) * BlockCount(height >> i) * 16;
        }

        var encoded = new byte[sizes.Sum()];
        uint threads = (uint)(maxThreads > 0 ? maxThreads : Environment.ProcessorCount);
        int status;
        fixed (byte* source = bgra)
        fixed (byte* destination = encoded)
        {
            status = Encode(source, (nuint)bgra.Length, (uint)width, (uint)height, ignoreAlpha ? 1 : 0,
                (uint)mipCount, threads, destination, (nuint)encoded.Length);
        }

        if (status != 0) throw new Bc7NativeEncoderException($"{LibraryName} returned {status} for {width}x{height}");

        var mips = new ReadOnlyMemory<byte>[mipCount];
        int offset = 0;
        for (int i = 0; i < mipCount; i++)
        {
            mips[i] = encoded.AsMemory(offset, sizes[i]);
            offset += sizes[i];
        }

        return mips;
    }

    private static int BlockCount(int size) => (Math.Max(1, size) + 3) / 4;

    private static string? ProbeLibrary()
    {
        try
        {
            uint version = GetAbiVersion();
            return version == AbiVersion ? null : $"ABI version {version}, expected {AbiVersion}";
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return ex.Message;
        }
    }

    [LibraryImport(LibraryName, EntryPoint = "umbra_bc7_abi_version")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    private static partial uint GetAbiVersion();

    [LibraryImport(LibraryName, EntryPoint = "umbra_bc7_encode")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    private static unsafe partial int Encode(byte* bgra, nuint bgraLength, uint width, uint height, int ignoreAlpha,
        uint mipCount, uint threads, byte* output, nuint outputLength);
}
