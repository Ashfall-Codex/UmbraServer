using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UmbraSync.API.Dto.CharaData;
using UmbraSync.API.Dto.HousingScenario;
using MareSynchronosServer.Utils;
using MareSynchronosShared.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace MareSynchronosServer.Hubs;

public partial class MareHub
{
    private const int HousingScenarioUnknownRevision = -1;
    private const int HousingScenarioMaxCipherBytes = 32 * 1024 * 1024;
    private const int HousingScenarioMaxDescriptionLength = 1024;

    [Authorize(Policy = "Identified")]
    public async Task<HousingScenarioUploadResultDto> HousingScenarioUpload(HousingScenarioUploadRequestDto dto)
    {
        _logger.LogCallInfo(MareHubLogger.Args(dto.ShareId));

        if (dto.ShareId == Guid.Empty || dto.CipherData is not { Length: > 0 and <= HousingScenarioMaxCipherBytes }
            || dto.Nonce is not { Length: 12 } || dto.Tag is not { Length: 16 } || dto.Salt is not { Length: > 0 and <= 64 })
        {
            _logger.LogCallWarning(MareHubLogger.Args(dto.ShareId, "payload refused"));
            return new HousingScenarioUploadResultDto { Status = HousingScenarioUploadStatus.Forbidden };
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

        var share = await DbContext.HousingScenarios.AsSplitQuery()
            .Include(s => s.AllowedIndividuals)
            .Include(s => s.AllowedSyncshells)
            .Include(s => s.AllowedEditors)
            .SingleOrDefaultAsync(s => s.Id == dto.ShareId)
            .ConfigureAwait(false);

        if (share == null && (dto.IsDelegated || dto.BaseContentRevision.HasValue))
        {
            return new HousingScenarioUploadResultDto { Status = HousingScenarioUploadStatus.NotFound };
        }

        // Partage inexistant : c'est une première publication, l'appelant en devient propriétaire.
        bool isOwner = share == null || !dto.IsDelegated && string.Equals(share.OwnerUID, UserUID, StringComparison.Ordinal);
        bool isEditor = !isOwner && (HousingScenarioIsEditor(share!)
            || await IsPlaceEditorAsync(share!.PlaceId, e => e.Place.EditorsCanEditNpcs).ConfigureAwait(false));
        if (!isOwner && !isEditor)
        {
            return new HousingScenarioUploadResultDto { Status = HousingScenarioUploadStatus.Forbidden };
        }
        
        if (share != null && dto.BaseContentRevision.HasValue && dto.BaseContentRevision.Value != share.ContentRevision)
        {
            _logger.LogCallWarning(MareHubLogger.Args(dto.ShareId, "content revision conflict"));
            return new HousingScenarioUploadResultDto
            {
                Status = HousingScenarioUploadStatus.Conflict,
                ContentRevision = HousingScenarioConflictRevision(isOwner, share.LastEditorUid, share.ContentRevision),
            };
        }

        if (isOwner)
        {
            ShareAddress? address = share == null ? null : ShareAddress.FromLocation(share.ServerId, share.TerritoryId, share.WardId, share.DivisionId, share.HouseId, share.RoomId);
            if (await IsShareAddressRefusedAsync(dto.ShareId, address, ShareAddress.From(dto.Location), isDecor: false).ConfigureAwait(false))
                return new HousingScenarioUploadResultDto { Status = HousingScenarioUploadStatus.Forbidden };
        }

        var place = isOwner ? await GetPlaceForUploadAsync(dto.PlaceId, share?.PlaceId).ConfigureAwait(false) : null;
        if (isOwner && PlaceIsMissing(dto.PlaceId, place))
        {
            _logger.LogCallWarning(MareHubLogger.Args(dto.ShareId, "place introuvable"));
            return new HousingScenarioUploadResultDto { Status = HousingScenarioUploadStatus.Forbidden };
        }

        var now = DateTime.UtcNow;
        bool isNew = share == null;
        if (share == null)
        {
            share = new HousingScenario
            {
                Id = dto.ShareId,
                OwnerUID = UserUID,
                CreatedUtc = now,
            };
            DbContext.HousingScenarios.Add(share);
        }

        if (isOwner || !string.IsNullOrWhiteSpace(dto.Description)) share.Description = Truncate(dto.Description ?? string.Empty, HousingScenarioMaxDescriptionLength);
        share.CipherData = dto.CipherData;
        share.Nonce = dto.Nonce;
        share.Salt = dto.Salt;
        share.Tag = dto.Tag;
        share.UpdatedUtc = now;
        share.ContentRevision++;
        share.LastEditorUid = isOwner ? null : UserUID;
        
        if (isOwner)
        {
            share.ServerId = dto.Location.ServerId;
            share.MapId = dto.Location.MapId;
            share.TerritoryId = dto.Location.TerritoryId;
            share.DivisionId = dto.Location.DivisionId;
            share.WardId = dto.Location.WardId;
            share.HouseId = dto.Location.HouseId;
            share.RoomId = dto.Location.RoomId;

            share.PlaceId = place?.Id;
            if (PlaceImposesAccess(place))
            {
                normalizedUsers = PlaceUsers(place!);
                normalizedGroups = PlaceGroups(place!);
            }

            share.AllowedIndividuals.Clear();
            foreach (var uid in normalizedUsers)
            {
                share.AllowedIndividuals.Add(new HousingScenarioAllowedUser
                {
                    ShareId = share.Id,
                    AllowedIndividualUid = uid,
                });
            }

            share.AllowedSyncshells.Clear();
            foreach (var gid in normalizedGroups)
            {
                share.AllowedSyncshells.Add(new HousingScenarioAllowedGroup
                {
                    ShareId = share.Id,
                    AllowedGroupGid = gid,
                });
            }

            if (isNew) ReplaceHousingScenarioEditors(share, dto.AllowedEditors);
        }

        if (!await TrySaveSharingAsync(share.Id).ConfigureAwait(false))
        {
            var current = await DbContext.HousingScenarios.Where(s => s.Id == dto.ShareId)
                .Select(s => new { s.ContentRevision, s.LastEditorUid })
                .SingleOrDefaultAsync().ConfigureAwait(false);
            return new HousingScenarioUploadResultDto
            {
                Status = HousingScenarioUploadStatus.Conflict,
                ContentRevision = HousingScenarioConflictRevision(isOwner, current?.LastEditorUid, current?.ContentRevision ?? 0),
            };
        }

        await NotifyStageEditAsync(share.Id).ConfigureAwait(false);

        return new HousingScenarioUploadResultDto
        {
            Status = HousingScenarioUploadStatus.Success,
            ContentRevision = share.ContentRevision,
        };
    }

    [Authorize(Policy = "Identified")]
    public async Task<HousingScenarioPayloadDto?> HousingScenarioDownload(Guid shareId)
    {
        _logger.LogCallInfo(MareHubLogger.Args(shareId));

        var share = await DbContext.HousingScenarios.AsSplitQuery()
            .Include(s => s.Place!).ThenInclude(p => p.AllowedIndividuals)
            .Include(s => s.Place!).ThenInclude(p => p.AllowedSyncshells)
            .Include(s => s.AllowedIndividuals)
            .Include(s => s.AllowedSyncshells)
            .Include(s => s.AllowedEditors)
            .SingleOrDefaultAsync(s => s.Id == shareId)
            .ConfigureAwait(false);

        if (share == null) return null;

        bool isOwner = string.Equals(share.OwnerUID, UserUID, StringComparison.Ordinal);
        if (!isOwner)
        {
            var reader = await LoadPlaceReaderAsync([share.Place]).ConfigureAwait(false);
            if (!HousingScenarioIsEditor(share, reader) && !PlaceShowsNpcs(share.Place)) return null;
            if (!HousingScenarioVisibleTo(share, reader)) return null;
        }

        return new HousingScenarioPayloadDto
        {
            ShareId = share.Id,
            CipherData = share.CipherData,
            Nonce = share.Nonce,
            Salt = share.Salt,
            Tag = share.Tag,
        };
    }

    [Authorize(Policy = "Identified")]
    public async Task<List<HousingScenarioEntryDto>> HousingScenarioGetOwn()
    {
        _logger.LogCallInfo();

        var shares = await DbContext.HousingScenarios.AsNoTracking().AsSplitQuery()
            .Include(s => s.Owner)
            .Include(s => s.AllowedIndividuals)
            .Include(s => s.AllowedSyncshells)
            .Include(s => s.AllowedEditors)
            .Where(s => s.OwnerUID == UserUID)
            .OrderByDescending(s => s.CreatedUtc)
            .ToListAsync().ConfigureAwait(false);

        var edited = await LoadOwnPlacesWithNpcEditorsAsync().ConfigureAwait(false);
        return shares.Select(s => MapHousingScenarioEntryDto(s, true, true, HasPlaceEditors(s, edited))).ToList();
    }

    /// <summary>
    /// Scènes appartenant à d'autres joueurs dont la modification nous a été confiée, quelle que soit
    /// leur localisation. HousingScenarioGetForLocation ne les révèle que sur place : sans cette
    /// requête, on ne peut pas savoir qu'une délégation existe ni où aller la chercher.
    /// </summary>
    [Authorize(Policy = "Identified")]
    public async Task<List<HousingScenarioEntryDto>> HousingScenarioGetDelegatedToMe()
    {
        _logger.LogCallInfo();

        var shares = await DbContext.HousingScenarios.AsNoTracking().AsSplitQuery()
            .Include(s => s.Place)
            .Include(s => s.Owner)
            .Where(s => s.OwnerUID != UserUID
                && (s.AllowedEditors.Any(e => e.EditorUid.ToUpper() == UserUID.ToUpper())
                    || (s.Place.EditorsCanEditNpcs && s.Place.AllowedEditors.Any(e => e.EditorUid == UserUID))))
            .OrderByDescending(s => s.UpdatedUtc)
            .ToListAsync().ConfigureAwait(false);

        return shares.Select(s => MapHousingScenarioEntryDto(s, false, true)).ToList();
    }

    [Authorize(Policy = "Identified")]
    public async Task<List<HousingScenarioEntryDto>> HousingScenarioGetForLocation(LocationInfo location)
    {
        _logger.LogCallInfo(MareHubLogger.Args(location.ServerId, location.TerritoryId));

        var shares = await DbContext.HousingScenarios.AsNoTracking().AsSplitQuery()
            .Include(s => s.Place!).ThenInclude(p => p.AllowedIndividuals)
            .Include(s => s.Place!).ThenInclude(p => p.AllowedSyncshells)
            .Include(s => s.Owner)
            .Include(s => s.AllowedIndividuals)
            .Include(s => s.AllowedSyncshells)
            .Include(s => s.AllowedEditors)
            .Where(s => s.ServerId == location.ServerId
                && s.TerritoryId == location.TerritoryId
                && s.DivisionId == location.DivisionId
                && s.WardId == location.WardId
                && s.HouseId == location.HouseId
                && s.RoomId == location.RoomId)
            .OrderByDescending(s => s.CreatedUtc)
            .ToListAsync().ConfigureAwait(false);

        var reader = await LoadPlaceReaderAsync(shares.Select(s => s.Place)).ConfigureAwait(false);

        var accessible = shares.Where(s =>
        {
            if (!PlaceShowsNpcs(s.Place)) return false;
            bool isOwner = string.Equals(s.OwnerUID, UserUID, StringComparison.Ordinal);
            if (isOwner) return true;
            return HousingScenarioVisibleTo(s, reader);
        }).ToList();

        var edited = accessible.Exists(s => string.Equals(s.OwnerUID, UserUID, StringComparison.Ordinal))
            ? await LoadOwnPlacesWithNpcEditorsAsync().ConfigureAwait(false)
            : [];

        return accessible.Select(s =>
        {
            bool isOwner = string.Equals(s.OwnerUID, UserUID, StringComparison.Ordinal);
            return MapHousingScenarioEntryDto(s, isOwner, isOwner || HousingScenarioIsEditor(s, reader), isOwner && HasPlaceEditors(s, edited));
        }).ToList();
    }

    [Authorize(Policy = "Identified")]
    public async Task<HousingScenarioEntryDto?> HousingScenarioUpdate(HousingScenarioUpdateRequestDto dto)
    {
        _logger.LogCallInfo(MareHubLogger.Args(dto.ShareId));

        // Réservé au propriétaire : description, autorisations et délégations sont son domaine.
        var share = await DbContext.HousingScenarios.AsSplitQuery()
            .Include(s => s.AllowedIndividuals)
            .Include(s => s.AllowedSyncshells)
            .Include(s => s.AllowedEditors)
            .Include(s => s.Owner)
            .SingleOrDefaultAsync(s => s.Id == dto.ShareId && s.OwnerUID == UserUID)
            .ConfigureAwait(false);

        if (share == null) return null;

        var description = Truncate(dto.Description ?? string.Empty, HousingScenarioMaxDescriptionLength);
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
            share.AllowedIndividuals.Add(new HousingScenarioAllowedUser
            {
                ShareId = share.Id,
                AllowedIndividualUid = uid,
            });
        }

        share.AllowedSyncshells.Clear();
        foreach (var gid in normalizedGroups)
        {
            share.AllowedSyncshells.Add(new HousingScenarioAllowedGroup
            {
                ShareId = share.Id,
                AllowedGroupGid = gid,
            });
        }

        ReplaceHousingScenarioEditors(share, dto.AllowedEditors);

        if (!await TrySaveSharingAsync(share.Id).ConfigureAwait(false)) return null;
        var edited = await LoadOwnPlacesWithNpcEditorsAsync().ConfigureAwait(false);
        return MapHousingScenarioEntryDto(share, true, true, HasPlaceEditors(share, edited));
    }

    [Authorize(Policy = "Identified")]
    public async Task<bool> HousingScenarioDelete(Guid shareId)
    {
        _logger.LogCallInfo(MareHubLogger.Args(shareId));

        int deleted = await DbContext.HousingScenarios
            .Where(s => s.Id == shareId && s.OwnerUID == UserUID)
            .ExecuteDeleteAsync().ConfigureAwait(false);
        return deleted > 0;
    }
    
    private static int HousingScenarioConflictRevision(bool isOwner, string? lastEditorUid, int contentRevision)
        => isOwner && lastEditorUid != null ? HousingScenarioUnknownRevision : contentRevision;

    private void ReplaceHousingScenarioEditors(HousingScenario share, List<string>? editors)
    {
        var normalized = (editors ?? new List<string>())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(NormalizeUid)
            .Where(uid => !string.Equals(uid, share.OwnerUID, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        share.AllowedEditors.Clear();
        foreach (var uid in normalized)
        {
            share.AllowedEditors.Add(new HousingScenarioAllowedEditor
            {
                ShareId = share.Id,
                EditorUid = uid,
            });
        }
    }

    private bool HousingScenarioIsEditor(HousingScenario share)
        => share.AllowedEditors.Any(e => string.Equals(e.EditorUid, UserUID, StringComparison.OrdinalIgnoreCase));

    private bool HousingScenarioIsEditor(HousingScenario share, PlaceReader reader)
        => HousingScenarioIsEditor(share) || (share.PlaceId is { } placeId && reader.NpcPlacesIEdit.Contains(placeId));

    private async Task<HashSet<Guid>> LoadOwnPlacesWithNpcEditorsAsync()
        => (await DbContext.SharePlaces.AsNoTracking()
            .Where(p => p.OwnerUID == UserUID && p.EditorsCanEditNpcs && p.AllowedEditors.Any())
            .Select(p => p.Id)
            .ToListAsync().ConfigureAwait(false)).ToHashSet();

    private static bool HasPlaceEditors(HousingScenario share, HashSet<Guid> placesWithEditors)
        => share.PlaceId is { } placeId && placesWithEditors.Contains(placeId);

    private static HousingScenarioEntryDto MapHousingScenarioEntryDto(HousingScenario share, bool isOwner, bool canEdit, bool hasPlaceEditors = false)
    {
        return new HousingScenarioEntryDto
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
            AllowedEditors = isOwner ? share.AllowedEditors.Select(e => e.EditorUid).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList() : [],
            CanEdit = canEdit,
            ContentRevision = share.ContentRevision,
            PlaceId = isOwner || share.Place != null ? share.PlaceId : null,
            PlaceName = share.Place?.Name ?? string.Empty,
            HasPlaceEditors = hasPlaceEditors,
            LastEditorUid = isOwner ? share.LastEditorUid ?? string.Empty : string.Empty,
        };
    }

    private bool HousingScenarioVisibleTo(HousingScenario share, PlaceReader reader)
        => HousingScenarioIsEditor(share, reader) || (PlaceImposesAccess(share.Place)
            ? PlaceGrantsAccess(share.Place!, reader)
            : !HousingScenarioHasAccessRestrictions(share) || HousingScenarioAccessibleToUser(share, reader.Groups));

    private static bool HousingScenarioHasAccessRestrictions(HousingScenario share)
    {
        return share.AllowedIndividuals.Count > 0 || share.AllowedSyncshells.Count > 0;
    }

    private bool HousingScenarioAccessibleToUser(HousingScenario share, IReadOnlyCollection<string> userGroups)
    {
        if (string.Equals(share.OwnerUID, UserUID, StringComparison.Ordinal)) return true;

        bool allowedByUser = share.AllowedIndividuals.Any(i => string.Equals(i.AllowedIndividualUid, UserUID, StringComparison.OrdinalIgnoreCase));
        if (allowedByUser) return true;
        if (HousingScenarioIsEditor(share)) return true;

        if (share.AllowedSyncshells.Count == 0) return false;
        var allowedGroups = share.AllowedSyncshells.Select(g => g.AllowedGroupGid).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return userGroups.Any(g => allowedGroups.Contains(g));
    }
}