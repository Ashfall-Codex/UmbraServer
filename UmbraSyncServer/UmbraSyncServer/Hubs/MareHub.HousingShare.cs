using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UmbraSync.API.Dto.CharaData;
using UmbraSync.API.Dto.HousingShare;
using MareSynchronosServer.Utils;
using MareSynchronosShared.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace MareSynchronosServer.Hubs;

public partial class MareHub
{
    [Authorize(Policy = "Identified")]
    public async Task HousingShareUpload(HousingShareUploadRequestDto dto)
    {
        _logger.LogCallInfo(MareHubLogger.Args(dto.ShareId));

        if (!HousingSharePayloadValidator.IsValid(dto.ShareId, dto.CipherData, dto.Nonce, dto.Salt, dto.Tag))
        {
            _logger.LogCallWarning(MareHubLogger.Args(dto.ShareId, "payload refuse"));
            throw new HubException("Housing share payload rejected");
        }

        var normalizedUsers = (dto.AllowedIndividuals ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(NormalizeUid)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var normalizedGroups = (dto.AllowedSyncshells ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(NormalizeGroup)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var share = await DbContext.HousingShares.AsSplitQuery()
            .Include(s => s.AllowedIndividuals)
            .Include(s => s.AllowedSyncshells)
            .SingleOrDefaultAsync(s => s.Id == dto.ShareId)
            .ConfigureAwait(false);

        if (share != null && !string.Equals(share.OwnerUID, UserUID, StringComparison.Ordinal))
        {
            return;
        }

        var place = await GetPlaceForUploadAsync(dto.PlaceId, share?.PlaceId).ConfigureAwait(false);
        if (PlaceIsMissing(dto.PlaceId, place))
        {
            _logger.LogCallWarning(MareHubLogger.Args(dto.ShareId, "place introuvable"));
            throw new HubException("Place not found");
        }

        var now = DateTime.UtcNow;
        if (share == null)
        {
            share = new HousingShare
            {
                Id = dto.ShareId,
                OwnerUID = UserUID,
                CreatedUtc = now,
            };
            DbContext.HousingShares.Add(share);
        }

        share.Description = dto.Description ?? string.Empty;
        share.ServerId = dto.Location.ServerId;
        share.MapId = dto.Location.MapId;
        share.TerritoryId = dto.Location.TerritoryId;
        share.DivisionId = dto.Location.DivisionId;
        share.WardId = dto.Location.WardId;
        share.HouseId = dto.Location.HouseId;
        share.RoomId = dto.Location.RoomId;
        share.CipherData = dto.CipherData ?? Array.Empty<byte>();
        share.Nonce = dto.Nonce ?? Array.Empty<byte>();
        share.Salt = dto.Salt ?? Array.Empty<byte>();
        share.Tag = dto.Tag ?? Array.Empty<byte>();
        share.UpdatedUtc = now;

        share.PlaceId = place?.Id;
        if (PlaceImposesAccess(place))
        {
            normalizedUsers = PlaceUsers(place!);
            normalizedGroups = PlaceGroups(place!);
        }

        share.AllowedIndividuals.Clear();
        foreach (var uid in normalizedUsers)
        {
            share.AllowedIndividuals.Add(new HousingShareAllowedUser
            {
                ShareId = share.Id,
                AllowedIndividualUid = uid,
            });
        }

        share.AllowedSyncshells.Clear();
        foreach (var gid in normalizedGroups)
        {
            share.AllowedSyncshells.Add(new HousingShareAllowedGroup
            {
                ShareId = share.Id,
                AllowedGroupGid = gid,
            });
        }

        await DbContext.SaveChangesAsync().ConfigureAwait(false);
    }

    [Authorize(Policy = "Identified")]
    public async Task<HousingSharePayloadDto?> HousingShareDownload(Guid shareId)
    {
        _logger.LogCallInfo(MareHubLogger.Args(shareId));

        var share = await DbContext.HousingShares.AsSplitQuery()
            .Include(s => s.Place!).ThenInclude(p => p.AllowedIndividuals)
            .Include(s => s.Place!).ThenInclude(p => p.AllowedSyncshells)
            .Include(s => s.AllowedIndividuals)
            .Include(s => s.AllowedSyncshells)
            .SingleOrDefaultAsync(s => s.Id == shareId)
            .ConfigureAwait(false);

        if (share == null) return null;

        if (!HousingSharePayloadValidator.IsValid(share))
        {
            _logger.LogCallWarning(MareHubLogger.Args(shareId, "payload invalide"));
            return null;
        }

        bool isOwner = string.Equals(share.OwnerUID, UserUID, StringComparison.Ordinal);
        if (!isOwner && !PlaceShowsFurniture(share.Place)) return null;
        if (!isOwner)
        {
            var bannedOwners = await GetBannedHousingShareOwnersAsync([share.OwnerUID]).ConfigureAwait(false);
            if (bannedOwners.Contains(share.OwnerUID)) return null;
        }

        if (!isOwner)
        {
            var reader = await LoadPlaceReaderAsync([share.Place]).ConfigureAwait(false);
            if (!HousingShareVisibleTo(share, reader)) return null;
        }

        return new HousingSharePayloadDto
        {
            ShareId = share.Id,
            CipherData = share.CipherData,
            Nonce = share.Nonce,
            Salt = share.Salt,
            Tag = share.Tag,
        };
    }

    [Authorize(Policy = "Identified")]
    public async Task<List<HousingShareEntryDto>> HousingShareGetOwn()
    {
        _logger.LogCallInfo();

        var shares = await DbContext.HousingShares.AsNoTracking().AsSplitQuery()
            .Include(s => s.Owner)
            .Include(s => s.AllowedIndividuals)
            .Include(s => s.AllowedSyncshells)
            .Where(s => s.OwnerUID == UserUID)
            .OrderByDescending(s => s.CreatedUtc)
            .ToListAsync().ConfigureAwait(false);

        return shares.Select(s => MapHousingShareEntryDto(s, true)).ToList();
    }

    [Authorize(Policy = "Identified")]
    public async Task<List<HousingShareEntryDto>> HousingShareGetForLocation(LocationInfo location)
    {
        _logger.LogCallInfo(MareHubLogger.Args(location.ServerId, location.TerritoryId));

        var shares = await DbContext.HousingShares.AsNoTracking().AsSplitQuery()
            .Include(s => s.Place!).ThenInclude(p => p.AllowedIndividuals)
            .Include(s => s.Place!).ThenInclude(p => p.AllowedSyncshells)
            .Include(s => s.Owner)
            .Include(s => s.AllowedIndividuals)
            .Include(s => s.AllowedSyncshells)
            .Where(s => s.ServerId == location.ServerId
                && s.TerritoryId == location.TerritoryId
                && s.DivisionId == location.DivisionId
                && s.WardId == location.WardId
                && s.HouseId == location.HouseId
                && s.RoomId == location.RoomId)
            .OrderByDescending(s => s.CreatedUtc)
            .ToListAsync().ConfigureAwait(false);

        var reader = await LoadPlaceReaderAsync(shares.Select(s => s.Place)).ConfigureAwait(false);

        var bannedOwners = await GetBannedHousingShareOwnersAsync(shares.Select(s => s.OwnerUID)).ConfigureAwait(false);

        var accessible = shares.Where(s =>
        {
            if (!PlaceShowsFurniture(s.Place)) return false;
            if (!HousingSharePayloadValidator.IsValid(s)) return false;
            bool isOwner = string.Equals(s.OwnerUID, UserUID, StringComparison.Ordinal);
            if (isOwner) return true;
            if (bannedOwners.Contains(s.OwnerUID)) return false;
            return HousingShareVisibleTo(s, reader);
        }).ToList();

        return accessible.Select(s => MapHousingShareEntryDto(s, string.Equals(s.OwnerUID, UserUID, StringComparison.Ordinal))).ToList();
    }

    [Authorize(Policy = "Identified")]
    public async Task<HousingShareEntryDto?> HousingShareUpdate(HousingShareUpdateRequestDto dto)
    {
        _logger.LogCallInfo(MareHubLogger.Args(dto.ShareId));

        var share = await DbContext.HousingShares.AsSplitQuery()
            .Include(s => s.AllowedIndividuals)
            .Include(s => s.AllowedSyncshells)
            .Include(s => s.Owner)
            .SingleOrDefaultAsync(s => s.Id == dto.ShareId && s.OwnerUID == UserUID)
            .ConfigureAwait(false);

        if (share == null) return null;

        share.Description = dto.Description ?? string.Empty;
        share.UpdatedUtc = DateTime.UtcNow;

        var normalizedUsers = dto.AllowedIndividuals
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(NormalizeUid)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var normalizedGroups = dto.AllowedSyncshells
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(NormalizeGroup)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var place = await GetPlaceForUploadAsync(null, share.PlaceId).ConfigureAwait(false);
        if (PlaceImposesAccess(place))
        {
            normalizedUsers = PlaceUsers(place!);
            normalizedGroups = PlaceGroups(place!);
        }

        share.AllowedIndividuals.Clear();
        foreach (var uid in normalizedUsers)
        {
            share.AllowedIndividuals.Add(new HousingShareAllowedUser
            {
                ShareId = share.Id,
                AllowedIndividualUid = uid,
            });
        }

        share.AllowedSyncshells.Clear();
        foreach (var gid in normalizedGroups)
        {
            share.AllowedSyncshells.Add(new HousingShareAllowedGroup
            {
                ShareId = share.Id,
                AllowedGroupGid = gid,
            });
        }

        await DbContext.SaveChangesAsync().ConfigureAwait(false);
        return MapHousingShareEntryDto(share, true);
    }

    [Authorize(Policy = "Identified")]
    public async Task<bool> HousingShareDelete(Guid shareId)
    {
        _logger.LogCallInfo(MareHubLogger.Args(shareId));

        var share = await DbContext.HousingShares.SingleOrDefaultAsync(s => s.Id == shareId && s.OwnerUID == UserUID).ConfigureAwait(false);
        if (share == null) return false;

        DbContext.HousingShares.Remove(share);
        await DbContext.SaveChangesAsync().ConfigureAwait(false);
        return true;
    }

    private static HousingShareEntryDto MapHousingShareEntryDto(HousingShare share, bool isOwner)
    {
        return new HousingShareEntryDto
        {
            Id = share.Id,
            Location = new LocationInfo
            {
                ServerId = share.ServerId,
                MapId = share.MapId,
                TerritoryId = share.TerritoryId,
                DivisionId = share.DivisionId,
                WardId = share.WardId,
                HouseId = share.HouseId,
                RoomId = share.RoomId,
            },
            Description = share.Description,
            CreatedUtc = share.CreatedUtc,
            UpdatedUtc = share.UpdatedUtc,
            IsOwner = isOwner,
            OwnerUid = share.OwnerUID,
            OwnerAlias = share.Owner?.Alias ?? string.Empty,
            AllowedIndividuals = isOwner ? share.AllowedIndividuals.Select(i => i.AllowedIndividualUid).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList() : [],
            AllowedSyncshells = isOwner ? share.AllowedSyncshells.Select(g => g.AllowedGroupGid).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList() : [],
            PlaceId = isOwner || share.Place != null ? share.PlaceId : null,
            PlaceName = share.Place?.Name ?? string.Empty,
        };
    }

    private async Task<HashSet<string>> GetBannedHousingShareOwnersAsync(IEnumerable<string> ownerUids)
    {
        var uids = ownerUids.Where(u => !string.IsNullOrEmpty(u)).Distinct(StringComparer.Ordinal).ToList();
        if (uids.Count == 0) return new HashSet<string>(StringComparer.Ordinal);

        var auth = DbContext.Auth.AsNoTracking();
        var banned = await auth
            .Where(a => uids.Contains(a.UserUID)
                && auth.Any(o => o.IsBanned
                    && (o.UserUID == (a.PrimaryUserUID ?? a.UserUID)
                        || o.PrimaryUserUID == (a.PrimaryUserUID ?? a.UserUID))))
            .Select(a => a.UserUID)
            .ToListAsync().ConfigureAwait(false);

        return banned.ToHashSet(StringComparer.Ordinal);
    }

    private bool HousingShareVisibleTo(HousingShare share, PlaceReader reader)
        => (PlaceImposesAccess(share.Place)
            ? PlaceGrantsAccess(share.Place!, reader)
            : !HousingShareHasAccessRestrictions(share) || HousingShareAccessibleToUser(share, reader.Groups));

    private static bool HousingShareHasAccessRestrictions(HousingShare share)
    {
        return share.AllowedIndividuals.Count > 0 || share.AllowedSyncshells.Count > 0;
    }

    private bool HousingShareAccessibleToUser(HousingShare share, IReadOnlyCollection<string> userGroups)
    {
        if (string.Equals(share.OwnerUID, UserUID, StringComparison.Ordinal)) return true;

        bool allowedByUser = share.AllowedIndividuals.Any(i => string.Equals(i.AllowedIndividualUid, UserUID, StringComparison.OrdinalIgnoreCase));
        if (allowedByUser) return true;

        if (share.AllowedSyncshells.Count == 0) return false;
        var allowedGroups = share.AllowedSyncshells.Select(g => g.AllowedGroupGid).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return userGroups.Any(g => allowedGroups.Contains(g));
    }
}
