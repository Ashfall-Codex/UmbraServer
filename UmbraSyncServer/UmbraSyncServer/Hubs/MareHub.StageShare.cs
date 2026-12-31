using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UmbraSync.API.Dto.StageShare;
using MareSynchronosServer.Utils;
using MareSynchronosShared.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace MareSynchronosServer.Hubs;

public partial class MareHub
{
    private const int StageShareMaxCipherBytes = 16 * 1024 * 1024;
    private const int StageShareMaxNameLength = 128;
    private const int StageShareMaxDescriptionLength = 1024;

    [Authorize(Policy = "Identified")]
    public async Task StageShareUpload(StageShareUploadRequestDto dto)
    {
        _logger.LogCallInfo(MareHubLogger.Args(dto.ShareId));

        var result = await StoreStageShareAsync(dto, legacy: true).ConfigureAwait(false);
        if (result.Status == StageSharePublishStatus.Conflict)
            throw new HubException("This stage was modified by an editor, update the plugin to publish it again");
    }

    [Authorize(Policy = "Identified")]
    public async Task<StageSharePublishResultDto> StageSharePublish(StageShareUploadRequestDto dto)
    {
        _logger.LogCallInfo(MareHubLogger.Args(dto.ShareId));

        return await StoreStageShareAsync(dto, legacy: false).ConfigureAwait(false);
    }

    private async Task<StageSharePublishResultDto> StoreStageShareAsync(StageShareUploadRequestDto dto, bool legacy)
    {
        if (dto.ShareId == Guid.Empty || dto.CipherData == null || dto.CipherData.Length == 0 || dto.CipherData.Length > StageShareMaxCipherBytes
            || dto.Nonce is not { Length: 12 } || dto.Tag is not { Length: 16 } || dto.Salt is not { Length: > 0 and <= 64 })
        {
            return new StageSharePublishResultDto { Status = StageSharePublishStatus.Invalid };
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

        var share = await DbContext.StageShares.AsSplitQuery()
            .Include(s => s.AllowedIndividuals)
            .Include(s => s.AllowedSyncshells)
            .SingleOrDefaultAsync(s => s.Id == dto.ShareId)
            .ConfigureAwait(false);

        if (share == null && dto.IsDelegated) return new StageSharePublishResultDto { Status = StageSharePublishStatus.NotFound };
        if (share == null && await DbContext.HousingScenarios.AnyAsync(s => s.Id == dto.ShareId).ConfigureAwait(false))
            return new StageSharePublishResultDto { Status = StageSharePublishStatus.Invalid };

        bool isOwner = share == null || (!dto.IsDelegated && string.Equals(share.OwnerUID, UserUID, StringComparison.Ordinal));
        if (!isOwner && (legacy || !await IsPlaceEditorAsync(share!.PlaceId, e => e.Place.EditorsCanEditDecors).ConfigureAwait(false)))
            return new StageSharePublishResultDto { Status = StageSharePublishStatus.Forbidden };

        if (share != null && (legacy ? share.LastEditorUid != null : !dto.Overwrite && dto.BaseContentRevision != share.ContentRevision))
        {
            _logger.LogCallWarning(MareHubLogger.Args(dto.ShareId, "content revision conflict"));
            return new StageSharePublishResultDto { Status = StageSharePublishStatus.Conflict, ContentRevision = share.ContentRevision };
        }

        if (!isOwner)
        {
            ApplyStageShareContent(share!, dto, UserUID);
            return await SaveStageShareAsync(share!).ConfigureAwait(false);
        }

        ShareAddress? address = share == null ? null : ShareAddress.FromStage(share.WorldId, share.TerritoryId, share.WardId, share.DivisionId, share.HouseId, share.RoomId);
        if (await IsShareAddressRefusedAsync(dto.ShareId, address, ShareAddress.From(dto.Location), isDecor: true).ConfigureAwait(false))
        {
            if (legacy) throw new HubException("This stage was refused: its address cannot change, or a sharing limit was reached");
            return new StageSharePublishResultDto { Status = StageSharePublishStatus.Forbidden };
        }

        var place = await GetPlaceForUploadAsync(dto.PlaceId, share?.PlaceId).ConfigureAwait(false);
        if (PlaceIsMissing(dto.PlaceId, place))
        {
            _logger.LogCallWarning(MareHubLogger.Args(dto.ShareId, "place introuvable"));
            throw new HubException("Place not found");
        }

        if (share == null)
        {
            share = new StageShare
            {
                Id = dto.ShareId,
                OwnerUID = UserUID,
                CreatedUtc = DateTime.UtcNow,
            };
            DbContext.StageShares.Add(share);
        }

        share.StageName = Truncate(dto.StageName ?? string.Empty, StageShareMaxNameLength);
        share.Description = Truncate(dto.Description ?? string.Empty, StageShareMaxDescriptionLength);
        share.WorldId = dto.Location.WorldId;
        share.TerritoryId = dto.Location.TerritoryId;
        share.WardId = dto.Location.WardId;
        share.DivisionId = dto.Location.DivisionId;
        share.HouseId = dto.Location.HouseId;
        share.RoomId = dto.Location.RoomId;
        ApplyStageShareContent(share, dto, legacy || dto.Overwrite || share.LastEditorUid == null ? null : UserUID);

        share.PlaceId = place?.Id;
        if (PlaceImposesAccess(place))
        {
            normalizedUsers = PlaceUsers(place!);
            normalizedGroups = PlaceGroups(place!);
        }

        share.AllowedIndividuals.Clear();
        foreach (var uid in normalizedUsers)
        {
            share.AllowedIndividuals.Add(new StageShareAllowedUser
            {
                ShareId = share.Id,
                AllowedIndividualUid = uid,
            });
        }

        share.AllowedSyncshells.Clear();
        foreach (var gid in normalizedGroups)
        {
            share.AllowedSyncshells.Add(new StageShareAllowedGroup
            {
                ShareId = share.Id,
                AllowedGroupGid = gid,
            });
        }

        return await SaveStageShareAsync(share).ConfigureAwait(false);
    }

    private static void ApplyStageShareContent(StageShare share, StageShareUploadRequestDto dto, string? editorUid)
    {
        share.StageFormatVersion = dto.StageFormatVersion;
        share.CipherData = dto.CipherData;
        share.Nonce = dto.Nonce;
        share.Salt = dto.Salt;
        share.Tag = dto.Tag;
        share.UpdatedUtc = DateTime.UtcNow;
        share.ContentRevision++;
        share.LastEditorUid = editorUid;
    }

    private async Task<StageSharePublishResultDto> SaveStageShareAsync(StageShare share)
    {
        if (await TrySaveSharingAsync(share.Id).ConfigureAwait(false))
        {
            await NotifyStageEditAsync(share.Id).ConfigureAwait(false);
            return new StageSharePublishResultDto { Status = StageSharePublishStatus.Success, ContentRevision = share.ContentRevision };
        }

        return new StageSharePublishResultDto
        {
            Status = StageSharePublishStatus.Conflict,
            ContentRevision = await DbContext.StageShares.Where(s => s.Id == share.Id).Select(s => s.ContentRevision).SingleOrDefaultAsync().ConfigureAwait(false),
        };
    }

    [Authorize(Policy = "Identified")]
    public async Task<StageSharePayloadDto?> StageShareDownload(Guid shareId)
    {
        _logger.LogCallInfo(MareHubLogger.Args(shareId));

        var share = await DbContext.StageShares.AsSplitQuery()
            .Include(s => s.Place!).ThenInclude(p => p.AllowedIndividuals)
            .Include(s => s.Place!).ThenInclude(p => p.AllowedSyncshells)
            .Include(s => s.AllowedIndividuals)
            .Include(s => s.AllowedSyncshells)
            .SingleOrDefaultAsync(s => s.Id == shareId)
            .ConfigureAwait(false);

        if (share == null) return null;

        bool isOwner = string.Equals(share.OwnerUID, UserUID, StringComparison.Ordinal);
        if (!isOwner)
        {
            var reader = await LoadPlaceReaderAsync([share.Place]).ConfigureAwait(false);
            if (!StageShareIsEditor(share, reader) && !PlaceShowsDecor(share.Place)) return null;
            if (!StageShareVisibleTo(share, reader)) return null;
        }

        return new StageSharePayloadDto
        {
            ShareId = share.Id,
            CipherData = share.CipherData,
            Nonce = share.Nonce,
            Salt = share.Salt,
            Tag = share.Tag,
            ContentRevision = share.ContentRevision,
        };
    }

    [Authorize(Policy = "Identified")]
    public async Task<List<StageShareEntryDto>> StageShareGetOwn()
    {
        _logger.LogCallInfo();

        var shares = await DbContext.StageShares.AsNoTracking().AsSplitQuery()
            .Include(s => s.Owner)
            .Include(s => s.AllowedIndividuals)
            .Include(s => s.AllowedSyncshells)
            .Where(s => s.OwnerUID == UserUID)
            .OrderByDescending(s => s.CreatedUtc)
            .ToListAsync().ConfigureAwait(false);

        return shares.Select(s => MapStageShareEntryDto(s, true, true)).ToList();
    }

    [Authorize(Policy = "Identified")]
    public async Task<List<StageShareEntryDto>> StageShareGetDelegatedToMe()
    {
        _logger.LogCallInfo();

        var shares = await DbContext.StageShares.AsNoTracking()
            .Where(s => s.OwnerUID != UserUID
                && s.Place.EditorsCanEditDecors
                && s.Place.AllowedEditors.Any(e => e.EditorUid == UserUID))
            .OrderByDescending(s => s.UpdatedUtc)
            .Select(s => new StageShare
            {
                Id = s.Id,
                OwnerUID = s.OwnerUID,
                Owner = s.Owner,
                StageName = s.StageName,
                Description = s.Description,
                StageFormatVersion = s.StageFormatVersion,
                WorldId = s.WorldId,
                TerritoryId = s.TerritoryId,
                WardId = s.WardId,
                DivisionId = s.DivisionId,
                HouseId = s.HouseId,
                RoomId = s.RoomId,
                PlaceId = s.PlaceId,
                Place = s.Place,
                CreatedUtc = s.CreatedUtc,
                UpdatedUtc = s.UpdatedUtc,
                ContentRevision = s.ContentRevision,
            })
            .ToListAsync().ConfigureAwait(false);

        return shares.Select(s => MapStageShareEntryDto(s, false, true)).ToList();
    }

    [Authorize(Policy = "Identified")]
    public async Task<List<StageShareEntryDto>> StageShareGetForLocation(StageLocationDto location)
    {
        _logger.LogCallInfo(MareHubLogger.Args(location.WorldId, location.TerritoryId));

        long worldId = location.WorldId;
        int territoryId = location.TerritoryId;
        var shares = await DbContext.StageShares.AsNoTracking().AsSplitQuery()
            .Include(s => s.Place!).ThenInclude(p => p.AllowedIndividuals)
            .Include(s => s.Place!).ThenInclude(p => p.AllowedSyncshells)
            .Include(s => s.Owner)
            .Include(s => s.AllowedIndividuals)
            .Include(s => s.AllowedSyncshells)
            .Where(s => s.WorldId == worldId
                && s.TerritoryId == territoryId
                && s.WardId == location.WardId
                && s.DivisionId == location.DivisionId
                && s.HouseId == location.HouseId
                && s.RoomId == location.RoomId)
            .OrderByDescending(s => s.CreatedUtc)
            .ToListAsync().ConfigureAwait(false);

        var reader = await LoadPlaceReaderAsync(shares.Select(s => s.Place)).ConfigureAwait(false);

        var accessible = shares.Where(s =>
        {
            if (!PlaceShowsDecor(s.Place)) return false;
            bool isOwner = string.Equals(s.OwnerUID, UserUID, StringComparison.Ordinal);
            if (isOwner) return true;
            return StageShareVisibleTo(s, reader);
        }).ToList();

        return accessible.Select(s =>
        {
            bool isOwner = string.Equals(s.OwnerUID, UserUID, StringComparison.Ordinal);
            return MapStageShareEntryDto(s, isOwner, isOwner || StageShareIsEditor(s, reader));
        }).ToList();
    }

    [Authorize(Policy = "Identified")]
    public async Task<StageShareEntryDto?> StageShareUpdate(StageShareUpdateRequestDto dto)
    {
        _logger.LogCallInfo(MareHubLogger.Args(dto.ShareId));

        var share = await DbContext.StageShares.AsSplitQuery()
            .Include(s => s.AllowedIndividuals)
            .Include(s => s.AllowedSyncshells)
            .Include(s => s.Owner)
            .SingleOrDefaultAsync(s => s.Id == dto.ShareId && s.OwnerUID == UserUID)
            .ConfigureAwait(false);

        if (share == null) return null;

        var description = Truncate(dto.Description ?? string.Empty, StageShareMaxDescriptionLength);
        if (!string.Equals(share.Description, description, StringComparison.Ordinal))
        {
            share.Description = description;
            share.UpdatedUtc = DateTime.UtcNow;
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

        var place = await GetPlaceForUploadAsync(null, share.PlaceId).ConfigureAwait(false);
        if (PlaceImposesAccess(place))
        {
            normalizedUsers = PlaceUsers(place!);
            normalizedGroups = PlaceGroups(place!);
        }

        share.AllowedIndividuals.Clear();
        foreach (var uid in normalizedUsers)
        {
            share.AllowedIndividuals.Add(new StageShareAllowedUser
            {
                ShareId = share.Id,
                AllowedIndividualUid = uid,
            });
        }

        share.AllowedSyncshells.Clear();
        foreach (var gid in normalizedGroups)
        {
            share.AllowedSyncshells.Add(new StageShareAllowedGroup
            {
                ShareId = share.Id,
                AllowedGroupGid = gid,
            });
        }

        if (!await TrySaveSharingAsync(share.Id).ConfigureAwait(false)) return null;
        return MapStageShareEntryDto(share, true, true);
    }

    [Authorize(Policy = "Identified")]
    public async Task<bool> StageShareDelete(Guid shareId)
    {
        _logger.LogCallInfo(MareHubLogger.Args(shareId));

        int deleted = await DbContext.StageShares
            .Where(s => s.Id == shareId && s.OwnerUID == UserUID)
            .ExecuteDeleteAsync().ConfigureAwait(false);
        return deleted > 0;
    }

    private static StageShareEntryDto MapStageShareEntryDto(StageShare share, bool isOwner, bool canEdit)
    {
        return new StageShareEntryDto
        {
            Id = share.Id,
            Location = new StageLocationDto((uint)share.WorldId, (ushort)share.TerritoryId, share.WardId, share.DivisionId, share.HouseId, share.RoomId),
            Description = share.Description,
            CreatedUtc = share.CreatedUtc,
            UpdatedUtc = share.UpdatedUtc,
            IsOwner = isOwner,
            OwnerUid = share.OwnerUID,
            OwnerAlias = share.Owner?.Alias ?? string.Empty,
            AllowedIndividuals = isOwner ? share.AllowedIndividuals.Select(i => i.AllowedIndividualUid).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList() : [],
            AllowedSyncshells = isOwner ? share.AllowedSyncshells.Select(g => g.AllowedGroupGid).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList() : [],
            StageName = share.StageName,
            StageFormatVersion = share.StageFormatVersion,
            PlaceId = isOwner || share.Place != null ? share.PlaceId : null,
            PlaceName = share.Place?.Name ?? string.Empty,
            CanEdit = canEdit,
            ContentRevision = share.ContentRevision,
            LastEditorUid = isOwner ? share.LastEditorUid ?? string.Empty : string.Empty,
        };
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];

    private bool StageShareVisibleTo(StageShare share, PlaceReader reader)
        => StageShareIsEditor(share, reader) || (PlaceImposesAccess(share.Place)
            ? PlaceGrantsAccess(share.Place!, reader)
            : !StageShareHasAccessRestrictions(share) || StageShareAccessibleToUser(share, reader.Groups));

    private static bool StageShareIsEditor(StageShare share, PlaceReader reader)
        => share.PlaceId is { } placeId && reader.DecorPlacesIEdit.Contains(placeId);

    private static bool StageShareHasAccessRestrictions(StageShare share)
    {
        return share.AllowedIndividuals.Count > 0 || share.AllowedSyncshells.Count > 0;
    }

    private bool StageShareAccessibleToUser(StageShare share, IReadOnlyCollection<string> userGroups)
    {
        if (string.Equals(share.OwnerUID, UserUID, StringComparison.Ordinal)) return true;

        bool allowedByUser = share.AllowedIndividuals.Any(i => string.Equals(i.AllowedIndividualUid, UserUID, StringComparison.OrdinalIgnoreCase));
        if (allowedByUser) return true;

        if (share.AllowedSyncshells.Count == 0) return false;
        var allowedGroups = share.AllowedSyncshells.Select(g => g.AllowedGroupGid).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return userGroups.Any(g => allowedGroups.Contains(g));
    }
}
