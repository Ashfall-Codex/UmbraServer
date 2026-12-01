using System.Collections.Concurrent;

namespace MareSynchronosAuthService.Services;

public sealed class IpAttemptLimiter
{
    private const int MaxKeyLength = 64;
    private const int MaxTrackedKeys = 100_000;
    private const string UnknownIp = "NoIp";
    private static readonly TimeSpan PruneInterval = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Func<DateTime> _utcNow;
    private long _nextPruneTicks;

    public IpAttemptLimiter(Func<DateTime>? utcNow = null)
    {
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public int TrackedKeys => _entries.Count;

    public int Count(string? key)
    {
        if (!TryNormalize(key, out string normalized))
            return 0;

        return _entries.TryGetValue(normalized, out Entry entry) && entry.ExpiresUtc > _utcNow() ? entry.Count : 0;
    }

    public int Increment(string? key, TimeSpan window)
    {
        if (window <= TimeSpan.Zero || !TryNormalize(key, out string normalized))
            return 0;

        DateTime now = _utcNow();
        Prune(now);

        if (_entries.Count >= MaxTrackedKeys && !_entries.ContainsKey(normalized))
            return 0;

        Entry updated = _entries.AddOrUpdate(normalized,
            _ => new Entry(1, now + window),
            (_, existing) => existing.ExpiresUtc > now
                ? existing with { Count = existing.Count + 1 }
                : new Entry(1, now + window));
        return updated.Count;
    }

    public void Extend(string? key, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero || !TryNormalize(key, out string normalized))
            return;

        DateTime now = _utcNow();
        while (_entries.TryGetValue(normalized, out Entry existing) && existing.ExpiresUtc > now)
        {
            if (_entries.TryUpdate(normalized, existing with { ExpiresUtc = now + duration }, existing))
                return;
        }
    }

    private static bool TryNormalize(string? key, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(key))
            return false;

        string trimmed = key.Trim();
        if (string.Equals(trimmed, UnknownIp, StringComparison.OrdinalIgnoreCase))
            return false;

        normalized = trimmed.Length > MaxKeyLength ? trimmed[..MaxKeyLength] : trimmed;
        return true;
    }

    private void Prune(DateTime now)
    {
        long due = Interlocked.Read(ref _nextPruneTicks);
        if (now.Ticks < due)
            return;
        if (Interlocked.CompareExchange(ref _nextPruneTicks, (now + PruneInterval).Ticks, due) != due)
            return;

        foreach (var pair in _entries)
        {
            if (pair.Value.ExpiresUtc <= now)
                _entries.TryRemove(pair);
        }
    }

    private readonly record struct Entry(int Count, DateTime ExpiresUtc);
}
