#nullable enable

using MareSynchronosServer.Services.AutoDetect;
using MareSynchronosServer.Utils;
using MareSynchronosShared.Data;
using MareSynchronosShared.Models;
using MareSynchronosShared.Services;
using MareSynchronosShared.Utils;
using MareSynchronosShared.Utils.Configuration;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis.Extensions.Core.Abstractions;
using UmbraSync.API.Data.Enum;
using UmbraSync.API.Data.Extensions;
using UmbraSync.API.Dto.Group;
using UmbraSync.API.SignalR;

namespace MareSynchronosServer.Services;

public enum GroupAdminStatus
{
    Ok,
    NotFound,
    Forbidden,
    Invalid,
}

public sealed record GroupAdminMember(string Uid, string? Alias, bool IsOwner, bool IsModerator, bool IsPinned, bool IsOnline, DateTime LastLoggedIn);

public sealed record GroupAdminBan(string Uid, string? Alias, string? Reason, DateTime BannedOn, string BannedByUid);

public sealed record GroupAdminDetails(
    Group Group, string ActorRole, int MemberCount, int EffectiveMaxUserCount, int AbsoluteMaxUserCount,
    AutoDetectMode DiscoveryMode, GroupProfile? Profile);

/// <summary>
/// Administration d'une syncshell au nom d'un UID explicite (« acteur »), partagée entre le hub
/// (acteur = appelant SignalR) et la façade Ashfall Connect (acteur = UID géré par le compte).
/// Mêmes règles de droits et mêmes notifications SignalR que le jeu : une modification faite
/// depuis Connect apparaît en direct chez les membres connectés.
/// </summary>
public sealed class GroupAdminService
{
    private readonly IDbContextFactory<MareDbContext> _dbFactory;
    private readonly IHubContext<Hubs.MareHub, IMareHub> _hub;
    private readonly IRedisDatabase _redis;
    private readonly OnlineSyncedPairCacheService _pairCache;
    private readonly AutoDetectScheduleCache _scheduleCache;
    private readonly IConfigurationService<ServerConfiguration> _config;
    private readonly ILogger<GroupAdminService> _logger;

    public GroupAdminService(IDbContextFactory<MareDbContext> dbFactory, IHubContext<Hubs.MareHub, IMareHub> hub,
        IRedisDatabase redis, OnlineSyncedPairCacheService pairCache, AutoDetectScheduleCache scheduleCache,
        IConfigurationService<ServerConfiguration> config, ILogger<GroupAdminService> logger)
    {
        _dbFactory = dbFactory;
        _hub = hub;
        _redis = redis;
        _pairCache = pairCache;
        _scheduleCache = scheduleCache;
        _config = config;
        _logger = logger;
    }

    private int DefaultGroupUserCount => _config.GetValueOrDefault(nameof(ServerConfiguration.DefaultGroupUserCount), 100);
    private int AbsoluteMaxGroupUserCount => _config.GetValueOrDefault(nameof(ServerConfiguration.AbsoluteMaxGroupUserCount), 200);

    private int EffectiveMax(Group group) => Math.Min(group.MaxUserCount > 0 ? group.MaxUserCount : DefaultGroupUserCount, AbsoluteMaxGroupUserCount);

    /// Rôle de l'acteur dans la syncshell : propriétaire, modérateur, ou aucun droit.
    private static async Task<(GroupAdminStatus Status, Group? Group, bool IsOwner)> AuthorizeAsync(MareDbContext db, string gid, string actorUid, bool ownerOnly = false)
    {
        var group = await db.Groups.SingleOrDefaultAsync(g => g.GID == gid).ConfigureAwait(false);
        if (group == null) return (GroupAdminStatus.NotFound, null, false);

        if (string.Equals(group.OwnerUID, actorUid, StringComparison.Ordinal)) return (GroupAdminStatus.Ok, group, true);
        if (ownerOnly) return (GroupAdminStatus.Forbidden, group, false);

        var isModerator = await db.GroupPairs.AnyAsync(p => p.GroupGID == gid && p.GroupUserUID == actorUid && p.IsModerator).ConfigureAwait(false);
        return isModerator ? (GroupAdminStatus.Ok, group, false) : (GroupAdminStatus.Forbidden, group, false);
    }

    /// Le jeu accepte l'UID ou l'alias du membre ciblé.
    private static Task<GroupPair?> FindMemberAsync(MareDbContext db, string gid, string uidOrAlias)
        => db.GroupPairs.Include(p => p.GroupUser)
            .SingleOrDefaultAsync(p => p.GroupGID == gid && (p.GroupUserUID == uidOrAlias || p.GroupUser.Alias == uidOrAlias));

    private static Task<List<string>> MemberUidsAsync(MareDbContext db, string gid)
        => db.GroupPairs.AsNoTracking().Where(p => p.GroupGID == gid).Select(p => p.GroupUserUID).ToListAsync();

    private async Task BroadcastGroupInfoAsync(MareDbContext db, Group group)
    {
        await db.Entry(group).Reference(g => g.Owner).LoadAsync().ConfigureAwait(false);
        var members = await MemberUidsAsync(db, group.GID).ConfigureAwait(false);
        await _hub.Clients.Users(members).Client_GroupSendInfo(new GroupInfoDto(group.ToGroupData(), group.Owner.ToUserData(), group.GetGroupPermissions())
        {
            IsTemporary = group.IsTemporary,
            ExpiresAt = group.ExpiresAt,
            AutoDetectVisible = group.AutoDetectVisible,
            PasswordTemporarilyDisabled = group.PasswordTemporarilyDisabled,
            MaxUserCount = EffectiveMax(group),
        }).ConfigureAwait(false);
    }

    public async Task<(GroupAdminStatus Status, GroupAdminDetails? Details)> GetDetailsAsync(string gid, string actorUid)
    {
        using var db = _dbFactory.CreateDbContext();
        var (status, group, isOwner) = await AuthorizeAsync(db, gid, actorUid).ConfigureAwait(false);
        if (status != GroupAdminStatus.Ok) return (status, null);

        var memberCount = await db.GroupPairs.CountAsync(p => p.GroupGID == gid).ConfigureAwait(false);
        var profile = await db.GroupProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.GroupGID == gid).ConfigureAwait(false);

        return (GroupAdminStatus.Ok, new GroupAdminDetails(group!, isOwner ? "owner" : "moderator", memberCount,
            EffectiveMax(group!), AbsoluteMaxGroupUserCount, DiscoveryMode(group!), profile));
    }

    private AutoDetectMode DiscoveryMode(Group group)
    {
        var schedule = _scheduleCache.Get(group.GID);
        if (!group.AutoDetectVisible && schedule == null) return AutoDetectMode.Off;
        if (schedule == null) return AutoDetectMode.Fulltime;
        return schedule.Recurring ? AutoDetectMode.Recurring : AutoDetectMode.Duration;
    }

    public async Task<(GroupAdminStatus Status, List<GroupAdminMember> Members)> GetMembersAsync(string gid, string actorUid)
    {
        using var db = _dbFactory.CreateDbContext();
        var (status, group, _) = await AuthorizeAsync(db, gid, actorUid).ConfigureAwait(false);
        if (status != GroupAdminStatus.Ok) return (status, []);

        var pairs = await db.GroupPairs.AsNoTracking().Include(p => p.GroupUser)
            .Where(p => p.GroupGID == gid).ToListAsync().ConfigureAwait(false);

        var keys = pairs.Select(p => "UID:" + p.GroupUserUID).ToHashSet(StringComparer.Ordinal);
        var online = keys.Count == 0 ? new Dictionary<string, string?>(StringComparer.Ordinal)
            : await _redis.GetAllAsync<string>(keys).ConfigureAwait(false);

        var members = pairs.Select(p => new GroupAdminMember(
                p.GroupUserUID,
                string.IsNullOrWhiteSpace(p.GroupUser.Alias) ? null : p.GroupUser.Alias,
                string.Equals(p.GroupUserUID, group!.OwnerUID, StringComparison.Ordinal),
                p.IsModerator,
                p.IsPinned,
                online.TryGetValue("UID:" + p.GroupUserUID, out var ident) && !string.IsNullOrEmpty(ident),
                p.GroupUser.LastLoggedIn))
            .ToList();
        return (GroupAdminStatus.Ok, members);
    }

    public async Task<(GroupAdminStatus Status, Group? Group, List<GroupAdminBan> Bans)> GetBansAsync(string gid, string actorUid)
    {
        using var db = _dbFactory.CreateDbContext();
        var (status, group, _) = await AuthorizeAsync(db, gid, actorUid).ConfigureAwait(false);
        if (status != GroupAdminStatus.Ok) return (status, group, []);

        var bans = await db.GroupBans.AsNoTracking().Include(b => b.BannedUser)
            .Where(b => b.GroupGID == gid).ToListAsync().ConfigureAwait(false);
        return (GroupAdminStatus.Ok, group, bans.Select(b => new GroupAdminBan(
            b.BannedUserUID, b.BannedUser?.Alias, b.BannedReason, b.BannedOn, b.BannedByUID)).ToList());
    }

    public async Task<GroupAdminStatus> SetPermissionsAsync(string gid, string actorUid, GroupPermissions permissions)
    {
        using var db = _dbFactory.CreateDbContext();
        var (status, group, _) = await AuthorizeAsync(db, gid, actorUid).ConfigureAwait(false);
        if (status != GroupAdminStatus.Ok) return status;

        group!.InvitesEnabled = !permissions.HasFlag(GroupPermissions.DisableInvites);
        group.PreferDisableSounds = permissions.HasFlag(GroupPermissions.DisableSounds);
        group.PreferDisableAnimations = permissions.HasFlag(GroupPermissions.DisableAnimations);
        group.PreferDisableVFX = permissions.HasFlag(GroupPermissions.DisableVFX);
        group.IsPaused = false;
        await db.SaveChangesAsync().ConfigureAwait(false);

        permissions.SetPaused(false);
        var members = await MemberUidsAsync(db, gid).ConfigureAwait(false);
        _pairCache.InvalidateUsers(members);
        await _hub.Clients.Users(members).Client_GroupChangePermissions(new GroupPermissionDto(group.ToGroupData(), permissions)).ConfigureAwait(false);
        return GroupAdminStatus.Ok;
    }

    public async Task<GroupAdminStatus> SetMaxUserCountAsync(string gid, string actorUid, int max)
    {
        using var db = _dbFactory.CreateDbContext();
        var (status, group, _) = await AuthorizeAsync(db, gid, actorUid).ConfigureAwait(false);
        if (status != GroupAdminStatus.Ok) return status;

        var newMax = Math.Clamp(max, 1, AbsoluteMaxGroupUserCount);
        if (group!.MaxUserCount == newMax) return GroupAdminStatus.Ok;

        group.MaxUserCount = newMax;
        await db.SaveChangesAsync().ConfigureAwait(false);
        await BroadcastGroupInfoAsync(db, group).ConfigureAwait(false);
        return GroupAdminStatus.Ok;
    }

    /// Réservé au propriétaire, 10 caractères minimum (même règle qu'en jeu).
    public async Task<GroupAdminStatus> SetPasswordAsync(string gid, string actorUid, string password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < 10) return GroupAdminStatus.Invalid;

        using var db = _dbFactory.CreateDbContext();
        var (status, group, _) = await AuthorizeAsync(db, gid, actorUid, ownerOnly: true).ConfigureAwait(false);
        if (status != GroupAdminStatus.Ok) return status;

        group!.HashedPassword = StringUtils.Sha256String(password);
        await db.SaveChangesAsync().ConfigureAwait(false);
        return GroupAdminStatus.Ok;
    }

    /// <summary>
    /// État voulu (et non bascule) : <c>null</c> laisse la valeur inchangée. Épingler demande
    /// modérateur ou propriétaire, nommer ou retirer un modérateur demande le propriétaire.
    /// Le propriétaire lui-même n'est jamais modérateur.
    /// </summary>
    public async Task<GroupAdminStatus> SetMemberInfoAsync(string gid, string actorUid, string targetUid, bool? pinned, bool? moderator)
    {
        using var db = _dbFactory.CreateDbContext();
        var (status, group, isOwner) = await AuthorizeAsync(db, gid, actorUid).ConfigureAwait(false);
        if (status != GroupAdminStatus.Ok) return status;

        var pair = await FindMemberAsync(db, gid, targetUid).ConfigureAwait(false);
        if (pair == null) return GroupAdminStatus.NotFound;

        if (moderator.HasValue)
        {
            if (!isOwner) return GroupAdminStatus.Forbidden;
            if (string.Equals(pair.GroupUserUID, group!.OwnerUID, StringComparison.Ordinal)) return GroupAdminStatus.Invalid;
            pair.IsModerator = moderator.Value;
        }
        if (pinned.HasValue) pair.IsPinned = pinned.Value;

        await db.SaveChangesAsync().ConfigureAwait(false);

        var members = await MemberUidsAsync(db, gid).ConfigureAwait(false);
        await _hub.Clients.Users(members).Client_GroupPairChangeUserInfo(
            new GroupPairUserInfoDto(group!.ToGroupData(), pair.ToUserData(), pair.GetGroupPairUserInfo())).ConfigureAwait(false);
        return GroupAdminStatus.Ok;
    }

    /// <summary>
    /// Retire un membre. Ni le propriétaire ni un modérateur ne peuvent être retirés.
    /// Notifie les restants, retire les partages de données ciblant la syncshell, puis, si le membre
    /// est en ligne, lui envoie la suppression du groupe et coupe les paires qui n'existaient que par lui.
    /// </summary>
    public async Task<GroupAdminStatus> RemoveMemberAsync(string gid, string actorUid, string targetUid)
    {
        using var db = _dbFactory.CreateDbContext();
        var (status, group, _) = await AuthorizeAsync(db, gid, actorUid).ConfigureAwait(false);
        if (status != GroupAdminStatus.Ok) return status;

        var pair = await FindMemberAsync(db, gid, targetUid).ConfigureAwait(false);
        if (pair == null) return GroupAdminStatus.NotFound;
        if (pair.IsModerator || string.Equals(group!.OwnerUID, pair.GroupUserUID, StringComparison.Ordinal)) return GroupAdminStatus.Forbidden;

        await RemovePairAsync(db, group, pair).ConfigureAwait(false);
        return GroupAdminStatus.Ok;
    }

    private async Task RemovePairAsync(MareDbContext db, Group group, GroupPair pair)
    {
        var uid = pair.GroupUserUID;
        var pairDto = new GroupPairDto(group.ToGroupData(), pair.ToUserData());

        db.GroupPairs.Remove(pair);
        await db.SaveChangesAsync().ConfigureAwait(false);

        var remaining = await db.GroupPairs.AsNoTracking().Where(p => p.GroupGID == group.GID).ToListAsync().ConfigureAwait(false);
        _pairCache.InvalidateUsers(remaining.Select(p => p.GroupUserUID).Append(uid));
        await _hub.Clients.Users(remaining.Select(p => p.GroupUserUID)).Client_GroupPairLeft(pairDto).ConfigureAwait(false);

        var sharedData = await db.CharaDataAllowances
            .Where(u => u.AllowedGroup != null && u.AllowedGroupGID == group.GID && u.ParentUploaderUID == uid)
            .ToListAsync().ConfigureAwait(false);
        db.CharaDataAllowances.RemoveRange(sharedData);
        await db.SaveChangesAsync().ConfigureAwait(false);

        var userIdent = await _redis.GetAsync<string>("UID:" + uid).ConfigureAwait(false);
        if (string.IsNullOrEmpty(userIdent)) return;

        await _hub.Clients.User(uid).Client_GroupDelete(new GroupDto(group.ToGroupData())).ConfigureAwait(false);

        var allUserPairs = await PairQueries.GetAllPairedClientsWithPauseStateAsync(db, uid).ConfigureAwait(false);
        foreach (var other in remaining)
        {
            var userPair = allUserPairs.SingleOrDefault(p => string.Equals(p.UID, other.GroupUserUID, StringComparison.Ordinal));
            if (userPair != null)
            {
                if (userPair.IsDirectlyPaused != PauseInfo.NoConnection) continue;
                if (userPair.IsPausedPerGroup is PauseInfo.Unpaused) continue;
            }

            var otherIdent = await _redis.GetAsync<string>("UID:" + other.GroupUserUID).ConfigureAwait(false);
            if (string.IsNullOrEmpty(otherIdent)) continue;

            await _hub.Clients.User(uid).Client_UserSendOffline(new(new(other.GroupUserUID))).ConfigureAwait(false);
            await _hub.Clients.User(other.GroupUserUID).Client_UserSendOffline(new(new(uid))).ConfigureAwait(false);
        }
    }

    public async Task<GroupAdminStatus> BanMemberAsync(string gid, string actorUid, string targetUid, string? reason)
    {
        using var db = _dbFactory.CreateDbContext();
        var (status, group, _) = await AuthorizeAsync(db, gid, actorUid).ConfigureAwait(false);
        if (status != GroupAdminStatus.Ok) return status;

        var pair = await FindMemberAsync(db, gid, targetUid).ConfigureAwait(false);
        if (pair == null) return GroupAdminStatus.NotFound;
        if (pair.IsModerator || string.Equals(group!.OwnerUID, pair.GroupUserUID, StringComparison.Ordinal)) return GroupAdminStatus.Forbidden;

        var alias = string.IsNullOrEmpty(pair.GroupUser.Alias) ? "-" : pair.GroupUser.Alias;
        db.GroupBans.Add(new GroupBan
        {
            BannedByUID = actorUid,
            BannedReason = $"{reason} (Alias at time of ban: {alias})",
            BannedOn = DateTime.UtcNow,
            BannedUserUID = pair.GroupUserUID,
            GroupGID = gid,
        });
        await db.SaveChangesAsync().ConfigureAwait(false);

        await RemovePairAsync(db, group, pair).ConfigureAwait(false);
        return GroupAdminStatus.Ok;
    }

    public async Task<GroupAdminStatus> UnbanAsync(string gid, string actorUid, string targetUid)
    {
        using var db = _dbFactory.CreateDbContext();
        var (status, _, _) = await AuthorizeAsync(db, gid, actorUid).ConfigureAwait(false);
        if (status != GroupAdminStatus.Ok) return status;

        var ban = await db.GroupBans.SingleOrDefaultAsync(b => b.GroupGID == gid && b.BannedUserUID == targetUid).ConfigureAwait(false);
        if (ban == null) return GroupAdminStatus.NotFound;

        db.GroupBans.Remove(ban);
        await db.SaveChangesAsync().ConfigureAwait(false);
        return GroupAdminStatus.Ok;
    }

    /// <summary>
    /// Annuaire en mode simple : visible en permanence (le mot de passe est alors suspendu, comme en jeu)
    /// ou masqué. Les programmations (durée, récurrence) restent réglées depuis le jeu.
    /// </summary>
    public async Task<GroupAdminStatus> SetDiscoveryAsync(string gid, string actorUid, bool visible)
    {
        using var db = _dbFactory.CreateDbContext();
        var (status, group, _) = await AuthorizeAsync(db, gid, actorUid).ConfigureAwait(false);
        if (status != GroupAdminStatus.Ok) return status;

        _scheduleCache.Clear(group!.GID);
        group.AutoDetectVisible = visible;
        group.PasswordTemporarilyDisabled = visible;
        await db.SaveChangesAsync().ConfigureAwait(false);
        await BroadcastGroupInfoAsync(db, group).ConfigureAwait(false);
        return GroupAdminStatus.Ok;
    }

    /// <summary>
    /// Description, étiquettes et NSFW. Les images, la couleur de bordure et la désactivation
    /// (modération) sont conservées telles quelles.
    /// </summary>
    public async Task<GroupAdminStatus> SetProfileTextAsync(string gid, string actorUid, string? description, string[]? tags, bool isNsfw)
    {
        using var db = _dbFactory.CreateDbContext();
        var (status, group, _) = await AuthorizeAsync(db, gid, actorUid).ConfigureAwait(false);
        if (status != GroupAdminStatus.Ok) return status;

        if (description != null && description.Length > 1500) description = description[..1500];
        if (string.IsNullOrWhiteSpace(description)) description = null;
        if (tags != null)
        {
            tags = tags.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).Select(t => t.Length > 50 ? t[..50] : t).Take(20).ToArray();
            if (tags.Length == 0) tags = null;
        }

        var profile = await db.GroupProfiles.SingleOrDefaultAsync(p => p.GroupGID == gid).ConfigureAwait(false);
        if (profile == null)
        {
            profile = new GroupProfile { GroupGID = gid };
            db.GroupProfiles.Add(profile);
        }

        profile.Description = description;
        profile.Tags = tags;
        profile.IsNSFW = isNsfw;
        await db.SaveChangesAsync().ConfigureAwait(false);

        await BroadcastProfileAsync(db, group!, profile).ConfigureAwait(false);
        return GroupAdminStatus.Ok;
    }

    /// <summary>
    /// Le contenu d'un profil masqué n'est envoyé qu'au propriétaire et aux modérateurs.
    /// </summary>
    public async Task BroadcastProfileAsync(MareDbContext db, Group group, GroupProfile profile)
    {
        var members = await db.GroupPairs.AsNoTracking().Where(p => p.GroupGID == group.GID)
            .Select(p => new { p.GroupUserUID, p.IsModerator }).ToListAsync().ConfigureAwait(false);
        var readers = members.Where(m => !profile.IsDisabled || m.IsModerator || string.Equals(m.GroupUserUID, group.OwnerUID, StringComparison.Ordinal))
            .Select(m => m.GroupUserUID).ToList();
        await _hub.Clients.Users(readers).Client_GroupSendProfile(new GroupProfileDto
        {
            Group = group.ToGroupData(),
            Description = profile.Description,
            Tags = profile.Tags,
            ProfileImageBase64 = profile.Base64ProfileImage,
            BannerImageBase64 = profile.Base64BannerImage,
            IsNsfw = profile.IsNSFW,
            IsDisabled = profile.IsDisabled,
            BorderColor = profile.BorderColor,
        }).ConfigureAwait(false);

        var others = members.Select(m => m.GroupUserUID).Except(readers, StringComparer.Ordinal).ToList();
        if (others.Count > 0)
            await _hub.Clients.Users(others).Client_GroupSendProfile(new GroupProfileDto { Group = group.ToGroupData(), IsDisabled = true }).ConfigureAwait(false);
    }
}
