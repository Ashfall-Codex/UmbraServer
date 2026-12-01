using MareSynchronosShared.Utils;
using UmbraSync.API.Dto.CharaData;

#nullable enable

namespace MareSynchronosServer.Utils;

public static class GamePathPolicy
{
    private const int MaxGamePathLength = 260;
    private const int MaxExtensionLength = 8;
    private const string ForbiddenChars = "\\:*?\"<>|";
    private static readonly string[] ModFileExtensions =
        [".mdl", ".tex", ".mtrl", ".tmb", ".pap", ".avfx", ".atex", ".sklb", ".eid", ".phyb", ".pbd", ".scd", ".skp", ".shpk", ".kdb"];

    public static bool IsSafeGamePath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > MaxGamePathLength || path[0] == ' ' || path[0] == '/')
            return false;

        foreach (char c in path)
        {
            if (c < 0x20 || c > 0x7E || ForbiddenChars.Contains(c))
                return false;
        }

        int segments = 0;
        int start = 0;
        while (start <= path.Length)
        {
            int end = path.IndexOf('/', start);
            if (end < 0)
                end = path.Length;

            ReadOnlySpan<char> segment = path.AsSpan(start, end - start);
            if (segment.IsEmpty || segment.IndexOfAnyExcept('.', ' ') < 0)
                return false;

            segments++;
            start = end + 1;
        }

        return segments >= 2 && HasSafeExtension(path);
    }

    public static bool IsSafeFileGamePath(string? path)
    {
        if (!IsSafeGamePath(path))
            return false;

        foreach (string extension in ModFileExtensions)
        {
            if (path!.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static List<GamePathEntry> SafeFiles(IEnumerable<GamePathEntry?>? entries)
        => Filter(entries, entry => FileHash.IsAccepted(entry.HashOrFileSwap) && IsSafeFileGamePath(entry.GamePath));

    public static List<GamePathEntry> SafeSwaps(IEnumerable<GamePathEntry?>? entries)
        => Filter(entries, entry => IsSafeGamePath(entry.HashOrFileSwap) && IsSafeFileGamePath(entry.GamePath));

    private static List<GamePathEntry> Filter(IEnumerable<GamePathEntry?>? entries, Func<GamePathEntry, bool> isSafe)
    {
        List<GamePathEntry> kept = [];
        foreach (GamePathEntry? entry in entries ?? [])
        {
            if (entry != null && isSafe(entry))
                kept.Add(entry);
        }
        return kept;
    }

    private static bool HasSafeExtension(string path)
    {
        ReadOnlySpan<char> fileName = path.AsSpan(path.LastIndexOf('/') + 1);
        int dot = fileName.LastIndexOf('.');
        if (dot <= 0)
            return false;

        ReadOnlySpan<char> extension = fileName[(dot + 1)..];
        if (extension.IsEmpty || extension.Length > MaxExtensionLength)
            return false;

        foreach (char c in extension)
        {
            if (!char.IsAsciiLetterOrDigit(c))
                return false;
        }
        return true;
    }
}
