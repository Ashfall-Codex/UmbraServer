using System.Collections.Concurrent;

namespace MareSynchronosAuthService.Services.Discovery;

public sealed class InMemoryPresenceStore : IDiscoveryPresenceStore
{
    private readonly ConcurrentDictionary<string, (string Uid, DateTimeOffset ExpiresAt, string? DisplayName, bool AllowRequests)> _presence = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _hashByUid = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (string TargetUid, string RequesterUid, DateTimeOffset ExpiresAt)> _tokens = new(StringComparer.Ordinal);
    private readonly Lock _writeLock = new();
    private readonly TimeSpan _presenceTtl;
    private readonly TimeSpan _tokenTtl;
    private readonly Timer _cleanupTimer;

    public InMemoryPresenceStore(TimeSpan presenceTtl, TimeSpan tokenTtl)
    {
        _presenceTtl = presenceTtl;
        _tokenTtl = tokenTtl;
        _cleanupTimer = new Timer(_ => Cleanup(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    public void Dispose()
    {
        _cleanupTimer.Dispose();
    }

    private void Cleanup()
    {
        var now = DateTimeOffset.UtcNow;
        lock (_writeLock)
        {
            foreach (var kv in _presence.ToArray())
            {
                if (kv.Value.ExpiresAt > now) continue;
                _presence.TryRemove(kv.Key, out _);
                _hashByUid.TryRemove(new KeyValuePair<string, string>(kv.Value.Uid, kv.Key));
            }
        }

        foreach (var kv in _tokens.ToArray())
        {
            if (kv.Value.ExpiresAt <= now) _tokens.TryRemove(kv.Key, out _);
        }
    }

    public PresencePublishResult Publish(string uid, string hash, string? displayName, bool allowRequests)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_writeLock)
        {
            if (_presence.TryGetValue(hash, out var current) && !string.Equals(current.Uid, uid, StringComparison.Ordinal))
            {
                if (current.ExpiresAt > now) return PresencePublishResult.HeldByAnotherUid;
                _hashByUid.TryRemove(new KeyValuePair<string, string>(current.Uid, hash));
            }

            if (_hashByUid.TryGetValue(uid, out var previous) && !string.Equals(previous, hash, StringComparison.Ordinal))
                RemoveOwned(previous, uid);

            _presence[hash] = (uid, now.Add(_presenceTtl), displayName, allowRequests);
            _hashByUid[uid] = hash;
            return PresencePublishResult.Stored;
        }
    }

    public void Unpublish(string uid)
    {
        // Remove all presence hashes owned by this uid
        lock (_writeLock)
        {
            if (_hashByUid.TryRemove(uid, out var hash))
                RemoveOwned(hash, uid);
        }
    }

    private void RemoveOwned(string hash, string uid)
    {
        if (_presence.TryGetValue(hash, out var entry) && string.Equals(entry.Uid, uid, StringComparison.Ordinal))
            _presence.TryRemove(hash, out _);
    }

    private bool TryGetOwn(string uid, out (string Uid, DateTimeOffset ExpiresAt, string? DisplayName, bool AllowRequests) entry)
    {
        entry = default;
        return _hashByUid.TryGetValue(uid, out var hash)
            && _presence.TryGetValue(hash, out entry)
            && string.Equals(entry.Uid, uid, StringComparison.Ordinal)
            && entry.ExpiresAt > DateTimeOffset.UtcNow;
    }

    // Seule la publication du joueur lui-même prolonge sa présence : interroger quelqu'un ne le garde pas découvrable.
    public (bool Found, string? Token, string TargetUid, string? DisplayName) TryMatchAndIssueToken(string requesterUid, string hash)
    {
        if (!_presence.TryGetValue(hash, out var entry) || entry.ExpiresAt <= DateTimeOffset.UtcNow)
            return (false, null, string.Empty, null);

        if (string.Equals(entry.Uid, requesterUid, StringComparison.Ordinal))
            return (false, null, string.Empty, null);

        // Visible but requests disabled → no token
        if (!entry.AllowRequests)
            return (true, null, entry.Uid, entry.DisplayName);

        var token = Guid.NewGuid().ToString("N");
        _tokens[token] = (entry.Uid, requesterUid, DateTimeOffset.UtcNow.Add(_tokenTtl));
        return (true, token, entry.Uid, entry.DisplayName);
    }

    public bool ConsumeToken(string token, string requesterUid, out string targetUid)
    {
        targetUid = string.Empty;
        // TryRemove d'abord : deux requêtes simultanées ne peuvent pas utiliser le même jeton
        if (!_tokens.TryRemove(token, out var info)) return false;
        if (info.ExpiresAt <= DateTimeOffset.UtcNow) return false;
        if (!string.Equals(info.RequesterUid, requesterUid, StringComparison.Ordinal)) return false;

        targetUid = info.TargetUid;
        return true;
    }

    public string? GetPublishedDisplayName(string uid)
    {
        return TryGetOwn(uid, out var entry) && !string.IsNullOrWhiteSpace(entry.DisplayName) ? entry.DisplayName : null;
    }

    public bool AcceptsRequests(string uid)
    {
        return TryGetOwn(uid, out var entry) && entry.AllowRequests;
    }
}
