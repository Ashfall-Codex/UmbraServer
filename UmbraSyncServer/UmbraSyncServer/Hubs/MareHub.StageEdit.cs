using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UmbraSync.API.Dto.StageShare;
using MareSynchronosServer.Utils;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace MareSynchronosServer.Hubs;

public partial class MareHub
{
    private static readonly TimeSpan StageEditLifetime = TimeSpan.FromMinutes(3);

    private sealed record StageEditTarget(Guid ShareId, string OwnerUid, int ContentRevision, List<string> Editors, bool IsNpcScene = false)
    {
        public bool Allows(string uid) => string.Equals(OwnerUid, uid, StringComparison.Ordinal) || Editors.Contains(uid, StringComparer.OrdinalIgnoreCase);
    }

    private static string StageEditKey(Guid shareId) => $"StageEdit:{shareId:N}";

    private static string StageEditUserKey(string uid) => $"StageEditUser:{uid}";

    private static string NpcEditUserKey(string uid) => $"NpcEditUser:{uid}";

    private string[] CurrentEditKeys => [StageEditUserKey(UserUID), NpcEditUserKey(UserUID)];

    [Authorize(Policy = "Identified")]
    public async Task<StageEditSessionDto> StageEditJoin(Guid shareId)
    {
        _logger.LogCallInfo(MareHubLogger.Args(shareId));

        var target = await LoadStageEditTargetAsync(shareId).ConfigureAwait(false);
        if (target == null || !target.Allows(UserUID))
        {
            await RemoveFromStageEditAsync(shareId).ConfigureAwait(false);
            return new StageEditSessionDto { ShareId = shareId, IsOpen = false };
        }

        var db = _redis.Database;
        string userKey = target.IsNpcScene ? NpcEditUserKey(UserUID) : StageEditUserKey(UserUID);
        string previous = await db.StringGetAsync(userKey).ConfigureAwait(false);
        if (Guid.TryParse(previous, out var previousId) && previousId != shareId)
            await RemoveFromStageEditAsync(previousId).ConfigureAwait(false);

        string key = StageEditKey(shareId);
        await db.SortedSetRemoveRangeByScoreAsync(key, double.NegativeInfinity, DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ConfigureAwait(false);
        bool isNew = await db.SortedSetAddAsync(key, UserUID, DateTimeOffset.UtcNow.Add(StageEditLifetime).ToUnixTimeSeconds()).ConfigureAwait(false);
        await db.KeyExpireAsync(key, StageEditLifetime).ConfigureAwait(false);
        await db.StringSetAsync(userKey, shareId.ToString("N"), StageEditLifetime).ConfigureAwait(false);

        var session = await DescribeStageEditAsync(target).ConfigureAwait(false);
        if (isNew) await SendStageEditAsync(session).ConfigureAwait(false);
        return session;
    }

    [Authorize(Policy = "Identified")]
    public async Task StageEditLeave(Guid shareId)
    {
        _logger.LogCallInfo(MareHubLogger.Args(shareId));

        await RemoveFromStageEditAsync(shareId).ConfigureAwait(false);
    }

    private async Task LeaveCurrentStageEditAsync()
    {
        foreach (string key in CurrentEditKeys)
        {
            string current = await _redis.Database.StringGetAsync(key).ConfigureAwait(false);
            if (Guid.TryParse(current, out var shareId)) await RemoveFromStageEditAsync(shareId).ConfigureAwait(false);
        }
    }

    private async Task RemoveFromStageEditAsync(Guid shareId)
    {
        var db = _redis.Database;
        foreach (string key in CurrentEditKeys)
        {
            string current = await db.StringGetAsync(key).ConfigureAwait(false);
            if (Guid.TryParse(current, out var currentId) && currentId == shareId)
                await db.KeyDeleteAsync(key).ConfigureAwait(false);
        }
        if (!await db.SortedSetRemoveAsync(StageEditKey(shareId), UserUID).ConfigureAwait(false)) return;
        await NotifyStageEditAsync(shareId).ConfigureAwait(false);
    }

    private async Task NotifyStageEditAsync(Guid shareId)
    {
        try
        {
            if (await _redis.Database.SortedSetLengthAsync(StageEditKey(shareId)).ConfigureAwait(false) == 0) return;
            if (await LoadStageEditTargetAsync(shareId).ConfigureAwait(false) is not { } target) return;
            await SendStageEditAsync(await DescribeStageEditAsync(target).ConfigureAwait(false)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogCallWarning(MareHubLogger.Args(shareId, "stage edit notification failed", ex.GetType().Name));
        }
    }

    private Task SendStageEditAsync(StageEditSessionDto session)
    {
        var others = session.Participants.Select(p => p.UID).Where(uid => !string.Equals(uid, UserUID, StringComparison.Ordinal)).ToList();
        return others.Count == 0 ? Task.CompletedTask : Clients.Users(others).Client_StageEditSessionUpdate(session);
    }

    private async Task<StageEditTarget?> LoadStageEditTargetAsync(Guid shareId)
    {
        var share = await DbContext.StageShares.AsNoTracking()
            .Where(s => s.Id == shareId)
            .Select(s => new { s.OwnerUID, s.PlaceId, s.ContentRevision })
            .SingleOrDefaultAsync().ConfigureAwait(false);
        if (share == null) return await LoadNpcEditTargetAsync(shareId).ConfigureAwait(false);

        List<string> editors = share.PlaceId is not { } placeId ? [] : await DbContext.SharePlaceAllowedEditors.AsNoTracking()
            .Where(e => e.PlaceId == placeId && e.Place.EditorsCanEditDecors)
            .Select(e => e.EditorUid)
            .ToListAsync().ConfigureAwait(false);
        return new StageEditTarget(shareId, share.OwnerUID, share.ContentRevision, editors);
    }

    private async Task<StageEditTarget?> LoadNpcEditTargetAsync(Guid shareId)
    {
        var share = await DbContext.HousingScenarios.AsNoTracking()
            .Where(s => s.Id == shareId)
            .Select(s => new { s.OwnerUID, s.PlaceId, s.ContentRevision, Editors = s.AllowedEditors.Select(e => e.EditorUid).ToList() })
            .SingleOrDefaultAsync().ConfigureAwait(false);
        if (share == null) return null;

        List<string> editors = share.PlaceId is not { } placeId ? [] : await DbContext.SharePlaceAllowedEditors.AsNoTracking()
            .Where(e => e.PlaceId == placeId && e.Place.EditorsCanEditNpcs)
            .Select(e => e.EditorUid)
            .ToListAsync().ConfigureAwait(false);
        return new StageEditTarget(shareId, share.OwnerUID, share.ContentRevision, [.. share.Editors, .. editors], IsNpcScene: true);
    }

    private async Task<StageEditSessionDto> DescribeStageEditAsync(StageEditTarget target)
    {
        var members = await _redis.Database.SortedSetRangeByScoreAsync(StageEditKey(target.ShareId), DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ConfigureAwait(false);
        var present = members.Select(m => m.ToString()).Where(target.Allows).ToList();
        var users = present.Count == 0 ? [] : await DbContext.Users.AsNoTracking()
            .Where(u => present.Contains(u.UID))
            .ToListAsync().ConfigureAwait(false);

        return new StageEditSessionDto
        {
            ShareId = target.ShareId,
            IsOpen = true,
            Participants = users.OrderBy(u => u.UID, StringComparer.Ordinal).Select(u => u.ToUserData()).ToList(),
            ContentRevision = target.ContentRevision,
        };
    }
}
