using MareSynchronosServer.Utils;
using MareSynchronosShared.Utils;
using Microsoft.EntityFrameworkCore;

#nullable enable

namespace MareSynchronosServer.Hubs;

public partial class MareHub
{
    private const string RejectedSessionItem = "umbra.session.rejected";
    private const string SessionCheckedAtItem = "umbra.session.checkedAt";
    private const string BannedSessionMessage = "Votre compte est banni du service.";
    private const string ReplacedKeySessionMessage = "Votre clé secrète a été remplacée. Saisissez la nouvelle clé pour vous reconnecter.";
    private static readonly TimeSpan SessionRecheckInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SessionCheckTimeout = TimeSpan.FromSeconds(5);

    private enum SessionRejection
    {
        None,
        Banned,
        KeyReplaced,
    }

    private bool IsRejectedSession
    {
        get
        {
            lock (Context.Items)
            {
                return Context.Items.ContainsKey(RejectedSessionItem);
            }
        }
    }

    internal async Task<bool> RejectInvalidSessionIfDueAsync()
    {
        long now = Environment.TickCount64;
        lock (Context.Items)
        {
            if (Context.Items.TryGetValue(SessionCheckedAtItem, out var raw) && raw is long last
                && now - last < (long)SessionRecheckInterval.TotalMilliseconds)
            {
                return false;
            }

            Context.Items[SessionCheckedAtItem] = now;
        }

        SessionRejection rejection = await EvaluateSessionSafelyAsync().ConfigureAwait(false);
        if (rejection == SessionRejection.None) return false;

        await EjectSessionAsync(rejection).ConfigureAwait(false);
        return true;
    }

    private async Task<bool> RejectInvalidSessionOnConnectAsync()
    {
        SessionRejection rejection = await EvaluateSessionSafelyAsync().ConfigureAwait(false);
        lock (Context.Items)
        {
            if (rejection == SessionRejection.None)
                Context.Items[SessionCheckedAtItem] = Environment.TickCount64;
            else
                Context.Items[RejectedSessionItem] = true;
        }

        if (rejection == SessionRejection.None) return false;

        await EjectSessionAsync(rejection).ConfigureAwait(false);
        return true;
    }

    private async Task<SessionRejection> EvaluateSessionSafelyAsync()
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Context.ConnectionAborted);
            timeout.CancelAfter(SessionCheckTimeout);
            return await EvaluateSessionAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "SessionGuard|check failed|{type}", ex.GetType().Name);
            return SessionRejection.None;
        }
    }

    private async Task<SessionRejection> EvaluateSessionAsync(CancellationToken ct)
    {
        string? uid = FindClaim(MareClaimTypes.Uid);
        string? charaIdent = FindClaim(MareClaimTypes.CharaIdent);
        if (string.IsNullOrEmpty(uid) || string.IsNullOrEmpty(charaIdent)) return SessionRejection.None;

        var keys = await DbContext.Auth.AsNoTracking()
            .Where(a => a.UserUID == uid)
            .Select(a => new { a.HashedKey, a.KeyFingerprint, a.IsBanned, a.PrimaryUserUID })
            .ToListAsync(ct).ConfigureAwait(false);
        if (keys.Count == 0) return SessionRejection.KeyReplaced;

        bool banned = keys.Exists(k => k.IsBanned);
        if (!banned)
        {
            string root = keys.Select(k => k.PrimaryUserUID).FirstOrDefault(p => !string.IsNullOrEmpty(p)) ?? uid;
            banned = await DbContext.Auth.AsNoTracking()
                .AnyAsync(a => a.IsBanned && (a.UserUID == root || a.PrimaryUserUID == root), ct).ConfigureAwait(false);
        }

        if (!banned)
        {
            banned = await DbContext.BannedUsers.AsNoTracking()
                .AnyAsync(b => b.CharacterIdentification == charaIdent, ct).ConfigureAwait(false);
        }

        if (banned) return SessionRejection.Banned;

        string? tokenFingerprint = FindClaim(MareClaimTypes.KeyFingerprint);
        if (!string.IsNullOrEmpty(tokenFingerprint)
            && !keys.Exists(k => string.Equals(k.KeyFingerprint ?? JwtPolicy.KeyFingerprint(k.HashedKey), tokenFingerprint, StringComparison.Ordinal)))
        {
            return SessionRejection.KeyReplaced;
        }

        return SessionRejection.None;
    }

    private async Task EjectSessionAsync(SessionRejection rejection)
    {
        _logger.LogCallWarning(MareHubLogger.Args("SessionRejected", rejection, Context.ConnectionId));

        try
        {
            await Clients.Caller.Client_ForceDisconnect(
                rejection == SessionRejection.Banned ? BannedSessionMessage : ReplacedKeySessionMessage).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "SessionGuard|notify failed|{type}", ex.GetType().Name);
        }

        Context.Abort();
    }

    private string? FindClaim(string type)
        => Context.User?.Claims.FirstOrDefault(c => string.Equals(c.Type, type, StringComparison.Ordinal))?.Value;
}
