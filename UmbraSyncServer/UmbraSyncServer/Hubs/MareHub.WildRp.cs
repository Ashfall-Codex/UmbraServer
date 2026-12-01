using UmbraSync.API.Dto.WildRp;
using MareSynchronosServer.Utils;
using MareSynchronosShared.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace MareSynchronosServer.Hubs;

public partial class MareHub
{
    [Authorize(Policy = "Identified")]
    public async Task<WildRpAnnouncementDto?> WildRpAnnounce(WildRpAnnounceRequestDto request)
    {
        _logger.LogCallInfo(MareHubLogger.Args(request?.WorldId, request?.TerritoryId));

        if (request == null || request.WorldId == 0 || request.TerritoryId == 0)
            return null;

        var rpProfileId = await ResolveOwnWildRpProfileIdAsync(request.RpProfileId).ConfigureAwait(false);

        var message = request.Message?.Trim();
        if (message != null && message.Length > 200)
            message = message[..200];

        var existing = await DbContext.WildRpAnnouncements
            .FirstOrDefaultAsync(a => a.UserUID == UserUID)
            .ConfigureAwait(false);

        if (existing != null)
            DbContext.WildRpAnnouncements.Remove(existing);

        var now = DateTime.UtcNow;
        var characterName = request.CharacterName?.Trim();
        if (characterName != null && characterName.Length > 60)
            characterName = characterName[..60];

        var announcement = new WildRpAnnouncement
        {
            UserUID = UserUID,
            WorldId = request.WorldId,
            TerritoryId = request.TerritoryId,
            WardId = request.WardId is > 0 ? request.WardId : null,
            CharacterName = characterName,
            Message = message,
            RpProfileId = rpProfileId,
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddHours(2)
        };

        DbContext.WildRpAnnouncements.Add(announcement);
        await DbContext.SaveChangesAsync().ConfigureAwait(false);

        var result = await DbContext.WildRpAnnouncements
            .Include(a => a.Owner)
            .Include(a => a.RpProfile)
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == announcement.Id)
            .ConfigureAwait(false);

        _logger.LogCallInfo(MareHubLogger.Args(announcement.Id, "Announced"));
        return result?.ToWildRpAnnouncementDto(forOwner: true);
    }

    private async Task<int?> ResolveOwnWildRpProfileIdAsync(int? requestedId)
    {
        if (requestedId is not { } id) return null;

        var ownerUid = await DbContext.CharacterRpProfiles.AsNoTracking()
            .Where(p => p.Id == id)
            .Select(p => p.UserUID)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);

        if (string.Equals(ownerUid, UserUID, StringComparison.Ordinal)) return id;

        if (ownerUid == null)
            _logger.LogCallInfo(MareHubLogger.Args(id, "fiche RP introuvable"), nameof(WildRpAnnounce));
        else
            _logger.LogCallWarning(MareHubLogger.Args(id, "fiche RP d'un tiers"), nameof(WildRpAnnounce));

        return null;
    }

    [Authorize(Policy = "Identified")]
    public async Task<bool> WildRpWithdraw()
    {
        _logger.LogCallInfo();

        var existing = await DbContext.WildRpAnnouncements
            .FirstOrDefaultAsync(a => a.UserUID == UserUID)
            .ConfigureAwait(false);

        if (existing == null) return false;

        DbContext.WildRpAnnouncements.Remove(existing);
        await DbContext.SaveChangesAsync().ConfigureAwait(false);

        _logger.LogCallInfo(MareHubLogger.Args("Withdrawn"));
        return true;
    }

    [Authorize(Policy = "Identified")]
    public async Task<WildRpListResponseDto> WildRpList(WildRpListRequestDto request)
    {
        request ??= new WildRpListRequestDto();

        _logger.LogCallInfo(MareHubLogger.Args(request.WorldId, request.Page));

        var now = DateTime.UtcNow;

        var expiredCount = await DbContext.WildRpAnnouncements
            .Where(a => a.ExpiresAtUtc <= now)
            .ExecuteDeleteAsync()
            .ConfigureAwait(false);

        if (expiredCount > 0)
            _logger.LogCallInfo(MareHubLogger.Args($"Purged {expiredCount} expired"));

        var query = DbContext.WildRpAnnouncements
            .Include(a => a.Owner)
            .Include(a => a.RpProfile)
            .AsNoTracking()
            .Where(a => a.ExpiresAtUtc > now);

        if (request.WorldId.HasValue && request.WorldId.Value > 0)
            query = query.Where(a => a.WorldId == request.WorldId.Value);

        var totalCount = await query.CountAsync().ConfigureAwait(false);

        var pageSize = Math.Clamp(request.PageSize, 1, 50);
        var page = Math.Max(request.Page, 0);

        var announcements = await query
            .OrderByDescending(a => a.CreatedAtUtc)
            .Skip(page * pageSize)
            .Take(pageSize)
            .ToListAsync()
            .ConfigureAwait(false);

        return new WildRpListResponseDto
        {
            Announcements = announcements.Select(a => a.ToWildRpAnnouncementDto()).ToList(),
            TotalCount = totalCount,
            Page = page,
            PageSize = pageSize
        };
    }

    [Authorize(Policy = "Identified")]
    public async Task<WildRpAnnouncementDto?> WildRpGetOwn()
    {
        _logger.LogCallInfo();

        var now = DateTime.UtcNow;
        var announcement = await DbContext.WildRpAnnouncements
            .Include(a => a.Owner)
            .Include(a => a.RpProfile)
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.UserUID == UserUID && a.ExpiresAtUtc > now)
            .ConfigureAwait(false);

        return announcement?.ToWildRpAnnouncementDto(forOwner: true);
    }
}
