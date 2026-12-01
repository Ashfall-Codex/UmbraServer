using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MareSynchronosAuthService.Services.Discovery;

namespace MareSynchronosAuthService.Services;

public class DiscoveryPresenceService : IHostedService, IDisposable
{
    private readonly ILogger<DiscoveryPresenceService> _logger;
    private readonly IDiscoveryPresenceStore _store;
    private readonly TimeSpan _presenceTtl = TimeSpan.FromMinutes(5);
    private readonly TimeSpan _tokenTtl = TimeSpan.FromMinutes(2);
    private const long ReportIntervalMs = 60_000;
    private long _unboundPublishes;
    private long _ownershipConflicts;
    private long _nextReportTick;

    public DiscoveryPresenceService(ILogger<DiscoveryPresenceService> logger, IDiscoveryPresenceStore store)
    {
        _logger = logger;
        _store = store;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    public PresencePublishResult Publish(string uid, string hash, string? displayName, bool allowRequests)
    {
        var result = _store.Publish(uid, hash, displayName, allowRequests);
        if (result == PresencePublishResult.HeldByAnotherUid)
        {
            Interlocked.Increment(ref _ownershipConflicts);
            _logger.LogDebug("Discovery presence refused for {uid}: hash held by another account", uid);
            ReportRejections();
        }
        else
        {
            _logger.LogDebug("Discovery presence publish for {uid}: {result}", uid, result);
        }

        return result;
    }

    public void ReportUnboundPublish(string uid)
    {
        Interlocked.Increment(ref _unboundPublishes);
        _logger.LogDebug("Discovery publish from {uid} does not match the character of its token", uid);
        ReportRejections();
    }

    public bool AcceptsRequests(string uid)
    {
        return _store.AcceptsRequests(uid);
    }

    private void ReportRejections()
    {
        long now = Environment.TickCount64;
        long due = Interlocked.Read(ref _nextReportTick);
        if (now < due) return;
        if (Interlocked.CompareExchange(ref _nextReportTick, now + ReportIntervalMs, due) != due) return;

        long unbound = Interlocked.Exchange(ref _unboundPublishes, 0);
        long conflicts = Interlocked.Exchange(ref _ownershipConflicts, 0);
        if (unbound > 0 || conflicts > 0)
        {
            _logger.LogWarning("Discovery : {unbound} publication(s) sans lien avec le personnage du jeton, {conflicts} tentative(s) sur une entrée tenue par un autre compte", unbound, conflicts);
        }
    }

    public void Unpublish(string uid)
    {
        _store.Unpublish(uid);
        _logger.LogDebug("Discovery presence unpublished for {uid}", uid);
    }

    public (bool Found, string? Token, string TargetUid, string? DisplayName) TryMatchAndIssueToken(string requesterUid, string hash)
    {
        var res = _store.TryMatchAndIssueToken(requesterUid, hash);
        return (res.Found, res.Token, res.TargetUid, res.DisplayName);
    }

    public bool ConsumeToken(string token, string requesterUid, out string targetUid)
    {
        return _store.ConsumeToken(token, requesterUid, out targetUid);
    }

    public string? GetPublishedDisplayName(string uid)
    {
        return _store.GetPublishedDisplayName(uid);
    }

    public void Dispose()
    {
        (_store as IDisposable)?.Dispose();
    }
}
