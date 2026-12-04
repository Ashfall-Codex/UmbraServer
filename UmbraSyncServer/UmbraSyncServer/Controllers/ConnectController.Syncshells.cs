#nullable enable

using MareSynchronosServer.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UmbraSync.API.Data.Enum;
using UmbraSync.API.Data.Extensions;

namespace MareSynchronosServer.Controllers;

/// <summary>
/// Administration des syncshells depuis Ashfall Connect. {uid} est l'UID lié au compte Connect ;
/// l'acteur est celui de ses UID gérés (principal ou secondaire) qui possède ou modère {gid}.
/// Toute la logique et les notifications SignalR passent par <see cref="GroupAdminService"/>,
/// le même code que les méthodes de hub appelées depuis le jeu.
/// </summary>
public sealed partial class ConnectController
{
    public sealed record SyncshellDetailsDto(
        string Gid, string? Alias, string Role, string ActorUid,
        int MemberCount, int MaxUserCount, int AbsoluteMaxUserCount,
        bool InvitesEnabled, bool DisableSounds, bool DisableAnimations, bool DisableVfx,
        bool HasPassword, string DiscoveryMode, bool IsTemporary, DateTime? ExpiresAt,
        string? Description, string[]? Tags, bool IsNsfw, bool ProfileDisabled);

    public sealed record SyncshellMemberDto(string Uid, string? Alias, bool IsOwner, bool IsModerator, bool IsPinned, bool IsOnline, DateTime LastLoggedIn);
    public sealed record SyncshellBanDto(string Uid, string? Alias, string? Reason, DateTime BannedOn, string BannedByUid);

    public sealed record SyncshellPermissionsRequest(bool InvitesEnabled, bool DisableSounds, bool DisableAnimations, bool DisableVfx);
    public sealed record SyncshellCapacityRequest(int MaxUserCount);
    public sealed record SyncshellPasswordRequest(string? Password);
    public sealed record SyncshellDiscoveryRequest(bool Visible);
    public sealed record SyncshellProfileRequest(string? Description, string[]? Tags, bool IsNsfw);
    public sealed record SyncshellMemberRequest(bool? Pinned, bool? Moderator);
    public sealed record SyncshellBanRequest(string? Uid, string? Reason);

    /// L'UID géré qui administre la syncshell : le propriétaire d'abord, sinon un modérateur.
    private async Task<string?> ResolveGroupActorAsync(string uid, string gid, CancellationToken ct)
    {
        var auths = await ResolveManagedAuthsAsync(uid, ct);
        if (auths.Count == 0) return null;
        var uids = auths.Select(a => a.UserUID).ToList();

        var owner = await _db.Groups.AsNoTracking()
            .Where(g => g.GID == gid && uids.Contains(g.OwnerUID))
            .Select(g => g.OwnerUID).FirstOrDefaultAsync(ct);
        if (owner != null) return owner;

        return await _db.GroupPairs.AsNoTracking()
            .Where(p => p.GroupGID == gid && p.IsModerator && uids.Contains(p.GroupUserUID))
            .Select(p => p.GroupUserUID).FirstOrDefaultAsync(ct);
    }

    private IActionResult FromStatus(GroupAdminStatus status) => status switch
    {
        GroupAdminStatus.Ok => NoContent(),
        GroupAdminStatus.NotFound => NotFound(new { error = "not_found" }),
        GroupAdminStatus.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { error = "forbidden" }),
        _ => BadRequest(new { error = "invalid" }),
    };

    private IActionResult UnknownSyncshell() => NotFound(new { error = "unknown_syncshell" });

    public sealed record SyncshellImageDto(string Gid, string ImageBase64);

    /// <summary>
    /// Logos des syncshells que ce compte possède ou modère, à part de la liste pour ne pas
    /// l'alourdir. Un profil désactivé (signalé) ne renvoie pas son image, comme le hub.
    /// </summary>
    [HttpGet("syncshell-images/{uid}")]
    [Authorize(Policy = "ConnectIncoming")]
    public async Task<IActionResult> GetSyncshellImages(string uid, CancellationToken ct)
    {
        var auths = await ResolveManagedAuthsAsync(uid, ct);
        if (auths.Count == 0) return NotFound(new { error = "unknown_uid" });
        var uids = auths.Select(a => a.UserUID).ToList();

        var gids = await _db.Groups.AsNoTracking()
            .Where(g => uids.Contains(g.OwnerUID))
            .Select(g => g.GID)
            .Union(_db.GroupPairs.AsNoTracking()
                .Where(gp => uids.Contains(gp.GroupUserUID) && gp.IsModerator)
                .Select(gp => gp.GroupGID))
            .ToListAsync(ct);
        if (gids.Count == 0) return Ok(Array.Empty<SyncshellImageDto>());

        var images = await _db.GroupProfiles.AsNoTracking()
            .Where(p => gids.Contains(p.GroupGID) && !p.IsDisabled && p.Base64ProfileImage != null && p.Base64ProfileImage != "")
            .Select(p => new SyncshellImageDto(p.GroupGID, p.Base64ProfileImage!))
            .ToListAsync(ct);

        return Ok(images);
    }

    [HttpGet("syncshells/{uid}/{gid}")]
    [Authorize(Policy = "ConnectIncoming")]
    public async Task<IActionResult> GetSyncshellDetails(string uid, string gid, CancellationToken ct)
    {
        var actor = await ResolveGroupActorAsync(uid, gid, ct);
        if (actor == null) return UnknownSyncshell();

        var (status, d) = await _groupAdmin.GetDetailsAsync(gid, actor);
        if (status != GroupAdminStatus.Ok || d == null) return FromStatus(status);

        var g = d.Group;
        var profile = d.Profile;
        return Ok(new SyncshellDetailsDto(
            g.GID, string.IsNullOrWhiteSpace(g.Alias) ? null : g.Alias, d.ActorRole, actor,
            d.MemberCount, d.EffectiveMaxUserCount, d.AbsoluteMaxUserCount,
            g.InvitesEnabled, g.PreferDisableSounds, g.PreferDisableAnimations, g.PreferDisableVFX,
            !string.IsNullOrEmpty(g.HashedPassword) && !g.PasswordTemporarilyDisabled,
            d.DiscoveryMode.ToString().ToLowerInvariant(), g.IsTemporary, g.ExpiresAt,
            profile?.Description, profile?.Tags, profile?.IsNSFW ?? false, profile?.IsDisabled ?? false));
    }

    [HttpGet("syncshells/{uid}/{gid}/members")]
    [Authorize(Policy = "ConnectIncoming")]
    public async Task<IActionResult> GetSyncshellMembers(string uid, string gid, CancellationToken ct)
    {
        var actor = await ResolveGroupActorAsync(uid, gid, ct);
        if (actor == null) return UnknownSyncshell();

        var (status, members) = await _groupAdmin.GetMembersAsync(gid, actor);
        if (status != GroupAdminStatus.Ok) return FromStatus(status);

        return Ok(members
            .OrderByDescending(m => m.IsOwner).ThenByDescending(m => m.IsModerator).ThenByDescending(m => m.IsPinned)
            .ThenBy(m => m.Alias ?? m.Uid, StringComparer.OrdinalIgnoreCase)
            .Select(m => new SyncshellMemberDto(m.Uid, m.Alias, m.IsOwner, m.IsModerator, m.IsPinned, m.IsOnline, m.LastLoggedIn)));
    }

    [HttpGet("syncshells/{uid}/{gid}/bans")]
    [Authorize(Policy = "ConnectIncoming")]
    public async Task<IActionResult> GetSyncshellBans(string uid, string gid, CancellationToken ct)
    {
        var actor = await ResolveGroupActorAsync(uid, gid, ct);
        if (actor == null) return UnknownSyncshell();

        var (status, _, bans) = await _groupAdmin.GetBansAsync(gid, actor);
        if (status != GroupAdminStatus.Ok) return FromStatus(status);

        return Ok(bans.OrderByDescending(b => b.BannedOn)
            .Select(b => new SyncshellBanDto(b.Uid, b.Alias, b.Reason, b.BannedOn, b.BannedByUid)));
    }

    [HttpPut("syncshells/{uid}/{gid}/permissions")]
    [Authorize(Policy = "ConnectIncoming")]
    public async Task<IActionResult> SetSyncshellPermissions(string uid, string gid, [FromBody] SyncshellPermissionsRequest req, CancellationToken ct)
    {
        var actor = await ResolveGroupActorAsync(uid, gid, ct);
        if (actor == null) return UnknownSyncshell();

        var permissions = GroupPermissions.NoneSet;
        permissions.SetDisableInvites(!req.InvitesEnabled);
        permissions.SetDisableSounds(req.DisableSounds);
        permissions.SetDisableAnimations(req.DisableAnimations);
        permissions.SetDisableVFX(req.DisableVfx);

        return FromStatus(await _groupAdmin.SetPermissionsAsync(gid, actor, permissions));
    }

    [HttpPut("syncshells/{uid}/{gid}/capacity")]
    [Authorize(Policy = "ConnectIncoming")]
    public async Task<IActionResult> SetSyncshellCapacity(string uid, string gid, [FromBody] SyncshellCapacityRequest req, CancellationToken ct)
    {
        var actor = await ResolveGroupActorAsync(uid, gid, ct);
        if (actor == null) return UnknownSyncshell();
        if (req.MaxUserCount < 1) return BadRequest(new { error = "invalid" });

        return FromStatus(await _groupAdmin.SetMaxUserCountAsync(gid, actor, req.MaxUserCount));
    }

    [HttpPut("syncshells/{uid}/{gid}/password")]
    [Authorize(Policy = "ConnectIncoming")]
    public async Task<IActionResult> SetSyncshellPassword(string uid, string gid, [FromBody] SyncshellPasswordRequest req, CancellationToken ct)
    {
        var actor = await ResolveGroupActorAsync(uid, gid, ct);
        if (actor == null) return UnknownSyncshell();

        return FromStatus(await _groupAdmin.SetPasswordAsync(gid, actor, req.Password ?? string.Empty));
    }

    [HttpPut("syncshells/{uid}/{gid}/discovery")]
    [Authorize(Policy = "ConnectIncoming")]
    public async Task<IActionResult> SetSyncshellDiscovery(string uid, string gid, [FromBody] SyncshellDiscoveryRequest req, CancellationToken ct)
    {
        var actor = await ResolveGroupActorAsync(uid, gid, ct);
        if (actor == null) return UnknownSyncshell();

        return FromStatus(await _groupAdmin.SetDiscoveryAsync(gid, actor, req.Visible));
    }

    [HttpPut("syncshells/{uid}/{gid}/profile")]
    [Authorize(Policy = "ConnectIncoming")]
    public async Task<IActionResult> SetSyncshellProfile(string uid, string gid, [FromBody] SyncshellProfileRequest req, CancellationToken ct)
    {
        var actor = await ResolveGroupActorAsync(uid, gid, ct);
        if (actor == null) return UnknownSyncshell();

        return FromStatus(await _groupAdmin.SetProfileTextAsync(gid, actor, req.Description, req.Tags, req.IsNsfw));
    }

    [HttpPut("syncshells/{uid}/{gid}/members/{memberUid}")]
    [Authorize(Policy = "ConnectIncoming")]
    public async Task<IActionResult> SetSyncshellMember(string uid, string gid, string memberUid, [FromBody] SyncshellMemberRequest req, CancellationToken ct)
    {
        var actor = await ResolveGroupActorAsync(uid, gid, ct);
        if (actor == null) return UnknownSyncshell();
        if (req.Pinned == null && req.Moderator == null) return BadRequest(new { error = "invalid" });

        return FromStatus(await _groupAdmin.SetMemberInfoAsync(gid, actor, memberUid, req.Pinned, req.Moderator));
    }

    [HttpDelete("syncshells/{uid}/{gid}/members/{memberUid}")]
    [Authorize(Policy = "ConnectIncoming")]
    public async Task<IActionResult> RemoveSyncshellMember(string uid, string gid, string memberUid, CancellationToken ct)
    {
        var actor = await ResolveGroupActorAsync(uid, gid, ct);
        if (actor == null) return UnknownSyncshell();

        return FromStatus(await _groupAdmin.RemoveMemberAsync(gid, actor, memberUid));
    }

    [HttpPost("syncshells/{uid}/{gid}/bans")]
    [Authorize(Policy = "ConnectIncoming")]
    public async Task<IActionResult> BanSyncshellMember(string uid, string gid, [FromBody] SyncshellBanRequest req, CancellationToken ct)
    {
        var actor = await ResolveGroupActorAsync(uid, gid, ct);
        if (actor == null) return UnknownSyncshell();
        if (string.IsNullOrWhiteSpace(req.Uid)) return BadRequest(new { error = "invalid" });

        var reason = req.Reason?.Trim();
        if (reason is { Length: > 200 }) reason = reason[..200];

        return FromStatus(await _groupAdmin.BanMemberAsync(gid, actor, req.Uid, reason));
    }

    [HttpDelete("syncshells/{uid}/{gid}/bans/{memberUid}")]
    [Authorize(Policy = "ConnectIncoming")]
    public async Task<IActionResult> UnbanSyncshellMember(string uid, string gid, string memberUid, CancellationToken ct)
    {
        var actor = await ResolveGroupActorAsync(uid, gid, ct);
        if (actor == null) return UnknownSyncshell();

        return FromStatus(await _groupAdmin.UnbanAsync(gid, actor, memberUid));
    }
}
