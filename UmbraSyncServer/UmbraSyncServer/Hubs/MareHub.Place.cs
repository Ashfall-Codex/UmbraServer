using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using UmbraSync.API.Dto.CharaData;
using UmbraSync.API.Dto.Place;
using UmbraSync.API.Dto.StageShare;
using MareSynchronosServer.Utils;
using MareSynchronosShared.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace MareSynchronosServer.Hubs;

public partial class MareHub
{
    private const int PlaceMaxPerUser = 200;
    private const int PlaceMaxNameLength = 64;
    private const int PlaceMaxAccessEntries = 5000;
    private const int PlaceMaxUidLength = 10;
    private const int PlaceMaxGidLength = 20;
    private const int PlaceMaxEditors = 50;

    [Authorize(Policy = "Identified")]
    public async Task<List<PlaceEntryDto>> PlaceGetOwn()
    {
        _logger.LogCallInfo();

        var places = await DbContext.SharePlaces.AsNoTracking().AsSplitQuery()
            .Include(p => p.AllowedIndividuals)
            .Include(p => p.AllowedSyncshells)
            .Include(p => p.AllowedEditors)
            .Where(p => p.OwnerUID == UserUID)
            .OrderBy(p => p.CreatedUtc)
            .ToListAsync().ConfigureAwait(false);

        return places.Select(MapPlaceEntryDto).ToList();
    }

    [Authorize(Policy = "Identified")]
    public async Task<PlaceEntryDto?> PlaceSave(PlaceSaveRequestDto dto)
    {
        _logger.LogCallInfo(MareHubLogger.Args(dto.Id));

        var name = Truncate((dto.Name ?? string.Empty).Trim(), PlaceMaxNameLength);
        if (dto.Id == Guid.Empty || name.Length == 0 || !Enum.IsDefined(dto.Kind) || !Enum.IsDefined(dto.Audience)) return null;

        var users = NormalizePlaceAccess(dto.AllowedIndividuals, NormalizeUid, PlaceMaxUidLength);
        var groups = NormalizePlaceAccess(dto.AllowedSyncshells, NormalizeGroup, PlaceMaxGidLength);
        if (users == null || groups == null) return null;

        var requestedEditors = NormalizePlaceEditors(dto.AllowedEditors);
        if (requestedEditors is { Length: > PlaceMaxEditors })
        {
            _logger.LogCallWarning(MareHubLogger.Args(dto.Id, "place editor limit reached"));
            return null;
        }

        var place = await DbContext.SharePlaces.AsSplitQuery()
            .Include(p => p.AllowedIndividuals)
            .Include(p => p.AllowedSyncshells)
            .Include(p => p.AllowedEditors)
            .SingleOrDefaultAsync(p => p.Id == dto.Id)
            .ConfigureAwait(false);
        if (place != null && !string.Equals(place.OwnerUID, UserUID, StringComparison.Ordinal)) return null;

        var now = DateTime.UtcNow;
        if (place == null)
        {
            int count = await DbContext.SharePlaces.CountAsync(p => p.OwnerUID == UserUID).ConfigureAwait(false);
            if (count >= PlaceMaxPerUser)
            {
                _logger.LogCallWarning(MareHubLogger.Args(dto.Id, "place limit reached"));
                return null;
            }

            place = new SharePlace { Id = dto.Id, OwnerUID = UserUID, CreatedUtc = now };
            DbContext.SharePlaces.Add(place);
        }

        int? previousAudience = DbContext.Entry(place).State == EntityState.Added ? null : place.Audience;
        place.Kind = (int)dto.Kind;
        place.Name = name;
        place.IsActive = dto.IsActive;
        place.FurnitureEnabled = dto.FurnitureEnabled;
        place.NpcEnabled = dto.NpcEnabled;
        place.DecorEnabled = dto.DecorEnabled;
        place.Audience = (int)dto.Audience;
        place.EditorsCanEditNpcs = dto.EditorsCanEditNpcs ?? place.EditorsCanEditNpcs;
        place.EditorsCanEditDecors = dto.EditorsCanEditDecors ?? place.EditorsCanEditDecors;
        place.UpdatedUtc = now;
        ApplyPlaceLocation(place, dto);
        if (requestedEditors != null)
        {
            var editors = await FindExistingUidsAsync(requestedEditors).ConfigureAwait(false);
            SyncAccess(place.AllowedEditors, e => e.EditorUid, editors, uid => new SharePlaceAllowedEditor { PlaceId = place.Id, EditorUid = uid });
        }

        bool listed = dto.Audience is PlaceAudience.PairsAndSyncshells or PlaceAudience.Chosen;
        if (!listed) (users, groups) = ([], []);
        bool accessChanged = previousAudience != (int)dto.Audience
            || !PlaceUsers(place).ToHashSet(StringComparer.Ordinal).SetEquals(users)
            || !PlaceGroups(place).ToHashSet(StringComparer.Ordinal).SetEquals(groups);
        ReplacePlaceAccess(place, users, groups);

        if (accessChanged && dto.Audience != PlaceAudience.AsPublished)
            await ApplyPlaceAccessToSharesAsync(place, null).ConfigureAwait(false);
        if (place.IsActive && dto.Kind == PlaceKind.Indoor)
            await DeactivateSiblingPlacesAsync(place).ConfigureAwait(false);

        if (!await TrySaveSharingAsync(place.Id).ConfigureAwait(false)) return null;
        return MapPlaceEntryDto(place);
    }

    [Authorize(Policy = "Identified")]
    public async Task<bool> PlaceAttachShares(PlaceAttachRequestDto dto)
    {
        _logger.LogCallInfo(MareHubLogger.Args(dto.PlaceId));

        var place = await DbContext.SharePlaces.AsSplitQuery()
            .Include(p => p.AllowedIndividuals)
            .Include(p => p.AllowedSyncshells)
            .SingleOrDefaultAsync(p => p.Id == dto.PlaceId && p.OwnerUID == UserUID)
            .ConfigureAwait(false);
        if (place == null) return false;

        var furnitureIds = (dto.HousingShareIds ?? []).Take(PlaceMaxAccessEntries).ToList();
        var scenarioIds = (dto.HousingScenarioIds ?? []).Take(PlaceMaxAccessEntries).ToList();
        var stageIds = (dto.StageShareIds ?? []).Take(PlaceMaxAccessEntries).ToList();
        if (furnitureIds.Count + scenarioIds.Count + stageIds.Count == 0) return true;

        await using var transaction = await DbContext.Database.BeginTransactionAsync().ConfigureAwait(false);
        await DbContext.HousingShares.Where(s => s.OwnerUID == UserUID && furnitureIds.Contains(s.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.PlaceId, place.Id)).ConfigureAwait(false);
        await DbContext.HousingScenarios.Where(s => s.OwnerUID == UserUID && scenarioIds.Contains(s.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.PlaceId, place.Id)).ConfigureAwait(false);
        await DbContext.StageShares.Where(s => s.OwnerUID == UserUID && stageIds.Contains(s.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.PlaceId, place.Id)).ConfigureAwait(false);

        if (place.Audience != (int)PlaceAudience.AsPublished)
        {
            await ApplyPlaceAccessToSharesAsync(place, furnitureIds.Concat(scenarioIds).Concat(stageIds).ToList()).ConfigureAwait(false);
            await DbContext.SaveChangesAsync().ConfigureAwait(false);
        }
        await transaction.CommitAsync().ConfigureAwait(false);
        return true;
    }

    [Authorize(Policy = "Identified")]
    public async Task<bool> PlaceDelete(Guid placeId)
    {
        _logger.LogCallInfo(MareHubLogger.Args(placeId));

        int deleted = await DbContext.SharePlaces
            .Where(p => p.Id == placeId && p.OwnerUID == UserUID)
            .ExecuteDeleteAsync().ConfigureAwait(false);
        return deleted > 0;
    }

    [Authorize(Policy = "Identified")]
    public async Task<bool> PlaceLeaveEditing(Guid placeId)
    {
        _logger.LogCallInfo(MareHubLogger.Args(placeId));

        await using var transaction = await DbContext.Database.BeginTransactionAsync().ConfigureAwait(false);
        int left = await DbContext.SharePlaceAllowedEditors
            .Where(e => e.PlaceId == placeId && e.EditorUid == UserUID)
            .ExecuteDeleteAsync().ConfigureAwait(false);
        left += await DbContext.HousingScenarioAllowedEditors
            .Where(e => e.Share.PlaceId == placeId && e.EditorUid.ToUpper() == UserUID.ToUpper())
            .ExecuteDeleteAsync().ConfigureAwait(false);
        await transaction.CommitAsync().ConfigureAwait(false);
        return left > 0;
    }

    private string[]? NormalizePlaceEditors(List<string>? editors)
        => editors?
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Where(uid => !string.Equals(uid, UserUID, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private async Task<List<string>> FindExistingUidsAsync(string[] uids)
    {
        if (uids.Length == 0) return [];

        var candidates = uids.Concat(uids.Select(NormalizeUid)).Distinct(StringComparer.Ordinal).ToList();
        return await DbContext.Users.AsNoTracking()
            .Where(u => candidates.Contains(u.UID))
            .Select(u => u.UID)
            .ToListAsync().ConfigureAwait(false);
    }

    private async Task<bool> IsPlaceEditorAsync(Guid? placeId, Expression<Func<SharePlaceAllowedEditor, bool>> hasRight)
        => placeId is { } id && await DbContext.SharePlaceAllowedEditors.AsNoTracking()
            .Where(e => e.PlaceId == id && e.EditorUid == UserUID)
            .AnyAsync(hasRight).ConfigureAwait(false);

    private async Task<bool> TrySaveSharingAsync(Guid id)
    {
        try
        {
            await DbContext.SaveChangesAsync().ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            _logger.LogCallWarning(MareHubLogger.Args(id, "concurrent update"));
            return false;
        }
    }

    private async Task<bool> IsShareAddressRefusedAsync(Guid shareId, ShareAddress? current, ShareAddress wanted, bool isDecor)
    {
        if (current is { } known)
        {
            if (known.IsSameAs(wanted)) return false;
            _logger.LogCallWarning(MareHubLogger.Args(shareId, "share address change refused"));
            return true;
        }

        if (!wanted.IsPlausible)
        {
            _logger.LogCallWarning(MareHubLogger.Args(shareId, "share address refused"));
            return true;
        }

        var decors = (await DbContext.StageShares.AsNoTracking().Where(s => s.OwnerUID == UserUID)
            .Select(s => new { s.WorldId, s.TerritoryId, s.WardId, s.DivisionId, s.HouseId, s.RoomId })
            .ToListAsync().ConfigureAwait(false))
            .ConvertAll(s => ShareAddress.FromStage(s.WorldId, s.TerritoryId, s.WardId, s.DivisionId, s.HouseId, s.RoomId));
        var scenes = (await DbContext.HousingScenarios.AsNoTracking().Where(s => s.OwnerUID == UserUID)
            .Select(s => new { s.ServerId, s.TerritoryId, s.WardId, s.DivisionId, s.HouseId, s.RoomId })
            .ToListAsync().ConfigureAwait(false))
            .ConvertAll(s => ShareAddress.FromLocation(s.ServerId, s.TerritoryId, s.WardId, s.DivisionId, s.HouseId, s.RoomId));

        if (isDecor ? decors.Count >= _maxStageSharesByUser : scenes.Count >= _maxHousingScenariosByUser)
        {
            _logger.LogCallWarning(MareHubLogger.Args(shareId, "share limit reached"));
            return true;
        }

        if (!wanted.IsResidential) return false;
        var homes = decors.Concat(scenes).Where(a => a.IsResidential).Select(a => a.Home).ToHashSet();
        if (homes.Contains(wanted.Home) || homes.Count < _maxSharedHomesByUser) return false;
        _logger.LogCallWarning(MareHubLogger.Args(shareId, "shared home limit reached"));
        return true;
    }

    private static string[]? NormalizePlaceAccess(List<string>? values, Func<string, string> normalize, int maxLength)
    {
        if (values is { Count: > PlaceMaxAccessEntries }) return null;

        var normalized = (values ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(normalize)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return Array.Exists(normalized, s => s.Length > maxLength) ? null : normalized;
    }

    private static void ApplyPlaceLocation(SharePlace place, PlaceSaveRequestDto dto)
    {
        place.ServerId = dto.Location.ServerId;
        place.MapId = dto.Location.MapId;
        place.TerritoryId = dto.Location.TerritoryId;
        place.DivisionId = dto.Location.DivisionId;
        place.WardId = dto.Location.WardId;
        place.HouseId = dto.Location.HouseId;
        place.RoomId = dto.Location.RoomId;

        var stage = dto.StageLocation ?? default;
        place.HasStageLocation = dto.StageLocation.HasValue;
        place.StageWorldId = stage.WorldId;
        place.StageTerritoryId = stage.TerritoryId;
        place.StageWardId = stage.WardId;
        place.StageDivisionId = stage.DivisionId;
        place.StageHouseId = stage.HouseId;
        place.StageRoomId = stage.RoomId;
    }

    private static void ReplacePlaceAccess(SharePlace place, string[] users, string[] groups)
    {
        SyncAccess(place.AllowedIndividuals, a => a.AllowedIndividualUid, users,
            uid => new SharePlaceAllowedUser { PlaceId = place.Id, AllowedIndividualUid = uid });
        SyncAccess(place.AllowedSyncshells, a => a.AllowedGroupGid, groups,
            gid => new SharePlaceAllowedGroup { PlaceId = place.Id, AllowedGroupGid = gid });
    }

    private static void SyncAccess<T>(ICollection<T> current, Func<T, string> key, IReadOnlyCollection<string> wanted, Func<string, T> create)
    {
        var expected = wanted.ToHashSet(StringComparer.Ordinal);
        foreach (var stale in current.Where(c => !expected.Contains(key(c))).ToList()) current.Remove(stale);
        var present = current.Select(key).ToHashSet(StringComparer.Ordinal);
        foreach (var value in expected.Where(v => !present.Contains(v))) current.Add(create(value));
    }

    private async Task ApplyPlaceAccessToSharesAsync(SharePlace place, List<Guid>? onlyIds)
    {
        var furniture = await DbContext.HousingShares.AsSplitQuery()
            .Include(s => s.AllowedIndividuals).Include(s => s.AllowedSyncshells)
            .Where(s => s.PlaceId == place.Id && (onlyIds == null || onlyIds.Contains(s.Id))).ToListAsync().ConfigureAwait(false);
        foreach (var share in furniture) CopyPlaceAccess(place, share);

        var scenarios = await DbContext.HousingScenarios.AsSplitQuery()
            .Include(s => s.AllowedIndividuals).Include(s => s.AllowedSyncshells)
            .Where(s => s.PlaceId == place.Id && (onlyIds == null || onlyIds.Contains(s.Id))).ToListAsync().ConfigureAwait(false);
        foreach (var share in scenarios) CopyPlaceAccess(place, share);

        var stages = await DbContext.StageShares.AsSplitQuery()
            .Include(s => s.AllowedIndividuals).Include(s => s.AllowedSyncshells)
            .Where(s => s.PlaceId == place.Id && (onlyIds == null || onlyIds.Contains(s.Id))).ToListAsync().ConfigureAwait(false);
        foreach (var share in stages) CopyPlaceAccess(place, share);
    }

    private static string[] PlaceUsers(SharePlace place) => place.AllowedIndividuals.Select(a => a.AllowedIndividualUid).ToArray();

    private static string[] PlaceGroups(SharePlace place) => place.AllowedSyncshells.Select(a => a.AllowedGroupGid).ToArray();

    private static void CopyPlaceAccess(SharePlace place, HousingShare share)
    {
        SyncAccess(share.AllowedIndividuals, a => a.AllowedIndividualUid, PlaceUsers(place), uid => new HousingShareAllowedUser { ShareId = share.Id, AllowedIndividualUid = uid });
        SyncAccess(share.AllowedSyncshells, a => a.AllowedGroupGid, PlaceGroups(place), gid => new HousingShareAllowedGroup { ShareId = share.Id, AllowedGroupGid = gid });
    }

    private static void CopyPlaceAccess(SharePlace place, HousingScenario share)
    {
        SyncAccess(share.AllowedIndividuals, a => a.AllowedIndividualUid, PlaceUsers(place), uid => new HousingScenarioAllowedUser { ShareId = share.Id, AllowedIndividualUid = uid });
        SyncAccess(share.AllowedSyncshells, a => a.AllowedGroupGid, PlaceGroups(place), gid => new HousingScenarioAllowedGroup { ShareId = share.Id, AllowedGroupGid = gid });
    }

    private static void CopyPlaceAccess(SharePlace place, StageShare share)
    {
        SyncAccess(share.AllowedIndividuals, a => a.AllowedIndividualUid, PlaceUsers(place), uid => new StageShareAllowedUser { ShareId = share.Id, AllowedIndividualUid = uid });
        SyncAccess(share.AllowedSyncshells, a => a.AllowedGroupGid, PlaceGroups(place), gid => new StageShareAllowedGroup { ShareId = share.Id, AllowedGroupGid = gid });
    }

    private async Task DeactivateSiblingPlacesAsync(SharePlace place)
    {
        if (place.HouseId == 0) return;

        var siblings = await DbContext.SharePlaces
            .Where(p => p.OwnerUID == place.OwnerUID && p.Id != place.Id && p.IsActive && p.Kind == place.Kind
                && p.ServerId == place.ServerId && p.TerritoryId == place.TerritoryId && p.DivisionId == place.DivisionId
                && p.WardId == place.WardId && p.HouseId == place.HouseId && p.RoomId == place.RoomId)
            .ToListAsync().ConfigureAwait(false);
        foreach (var sibling in siblings) sibling.IsActive = false;
    }

    private async Task<SharePlace?> GetPlaceForUploadAsync(Guid? requestedPlaceId, Guid? currentPlaceId)
    {
        if (requestedPlaceId is { } requested && requested != Guid.Empty)
        {
            var place = await LoadOwnPlaceAsync(requested).ConfigureAwait(false);
            if (place != null) return place;
        }
        return currentPlaceId is { } current ? await LoadOwnPlaceAsync(current).ConfigureAwait(false) : null;
    }

    private Task<SharePlace?> LoadOwnPlaceAsync(Guid placeId)
        => DbContext.SharePlaces.AsSplitQuery()
            .Include(p => p.AllowedIndividuals)
            .Include(p => p.AllowedSyncshells)
            .SingleOrDefaultAsync(p => p.Id == placeId && p.OwnerUID == UserUID);

    private static bool PlaceImposesAccess(SharePlace? place)
        => place != null && place.Audience != (int)PlaceAudience.AsPublished;

    private static bool PlaceShowsFurniture(SharePlace? place) => place == null || (place.IsActive && place.FurnitureEnabled);

    private static bool PlaceShowsNpcs(SharePlace? place) => place == null || (place.IsActive && place.NpcEnabled);

    private static bool PlaceShowsDecor(SharePlace? place) => place == null || (place.IsActive && place.DecorEnabled);

    private static bool PlaceIsMissing(Guid? requestedPlaceId, SharePlace? place)
        => requestedPlaceId is { } requested && requested != Guid.Empty && place?.Id != requested;

    private sealed record PlaceReader(HashSet<string> Groups, HashSet<string> OwnersPairedWithMe, HashSet<string> OwnersInMySyncshells,
        HashSet<Guid> NpcPlacesIEdit, HashSet<Guid> DecorPlacesIEdit);

    private async Task<PlaceReader> LoadPlaceReaderAsync(IEnumerable<SharePlace?> places)
    {
        var groups = await DbContext.GroupPairs.AsNoTracking()
            .Where(p => p.GroupUserUID == UserUID)
            .Select(p => p.GroupGID)
            .ToListAsync().ConfigureAwait(false);

        var known = places.OfType<SharePlace>().DistinctBy(p => p.Id).ToList();
        var owners = known
            .Where(p => p.Audience == (int)PlaceAudience.PairsAndSyncshells)
            .Select(p => p.OwnerUID)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        List<string> paired = [];
        List<string> sameSyncshell = [];
        if (owners.Count > 0)
        {
            paired = await DbContext.ClientPairs.AsNoTracking()
                .Where(p => p.OtherUserUID == UserUID && owners.Contains(p.UserUID))
                .Select(p => p.UserUID)
                .ToListAsync().ConfigureAwait(false);
            sameSyncshell = await DbContext.GroupPairs.AsNoTracking()
                .Where(p => owners.Contains(p.GroupUserUID) && groups.Contains(p.GroupGID))
                .Select(p => p.GroupUserUID)
                .Distinct()
                .ToListAsync().ConfigureAwait(false);
        }

        HashSet<Guid> npcPlaces = [];
        HashSet<Guid> decorPlaces = [];
        if (known.Count > 0)
        {
            var placeIds = known.Select(p => p.Id).ToList();
            var edited = await DbContext.SharePlaceAllowedEditors.AsNoTracking()
                .Where(e => e.EditorUid == UserUID && placeIds.Contains(e.PlaceId))
                .Select(e => new { e.PlaceId, e.Place.EditorsCanEditNpcs, e.Place.EditorsCanEditDecors })
                .ToListAsync().ConfigureAwait(false);
            npcPlaces = edited.Where(e => e.EditorsCanEditNpcs).Select(e => e.PlaceId).ToHashSet();
            decorPlaces = edited.Where(e => e.EditorsCanEditDecors).Select(e => e.PlaceId).ToHashSet();
        }

        return new PlaceReader(groups.ToHashSet(StringComparer.OrdinalIgnoreCase), paired.ToHashSet(StringComparer.Ordinal), sameSyncshell.ToHashSet(StringComparer.Ordinal),
            npcPlaces, decorPlaces);
    }

    private bool PlaceGrantsAccess(SharePlace place, PlaceReader reader) => (PlaceAudience)place.Audience switch
    {
        PlaceAudience.Everyone => true,
        PlaceAudience.PairsAndSyncshells => reader.OwnersPairedWithMe.Contains(place.OwnerUID) || reader.OwnersInMySyncshells.Contains(place.OwnerUID),
        PlaceAudience.Chosen => place.AllowedIndividuals.Any(a => string.Equals(a.AllowedIndividualUid, UserUID, StringComparison.OrdinalIgnoreCase))
            || place.AllowedSyncshells.Any(a => reader.Groups.Contains(a.AllowedGroupGid)),
        _ => false,
    };

    private static PlaceEntryDto MapPlaceEntryDto(SharePlace place)
        => new()
        {
            Id = place.Id,
            Kind = (PlaceKind)place.Kind,
            Name = place.Name,
            Location = new LocationInfo
            {
                ServerId = place.ServerId,
                MapId = place.MapId,
                TerritoryId = place.TerritoryId,
                DivisionId = place.DivisionId,
                WardId = place.WardId,
                HouseId = place.HouseId,
                RoomId = place.RoomId,
            },
            StageLocation = place.HasStageLocation
                ? new StageLocationDto((uint)place.StageWorldId, (ushort)place.StageTerritoryId, place.StageWardId, place.StageDivisionId, place.StageHouseId, place.StageRoomId)
                : null,
            IsActive = place.IsActive,
            FurnitureEnabled = place.FurnitureEnabled,
            NpcEnabled = place.NpcEnabled,
            DecorEnabled = place.DecorEnabled,
            Audience = (PlaceAudience)place.Audience,
            AllowedIndividuals = place.AllowedIndividuals.Select(a => a.AllowedIndividualUid).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
            AllowedSyncshells = place.AllowedSyncshells.Select(a => a.AllowedGroupGid).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
            CreatedUtc = place.CreatedUtc,
            UpdatedUtc = place.UpdatedUtc,
            AllowedEditors = place.AllowedEditors.Select(e => e.EditorUid).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
            EditorsCanEditNpcs = place.EditorsCanEditNpcs,
            EditorsCanEditDecors = place.EditorsCanEditDecors,
        };
}
