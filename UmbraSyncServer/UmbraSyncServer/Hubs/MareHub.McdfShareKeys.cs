using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using MareSynchronosServer.Utils;
using MareSynchronosShared.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using UmbraSync.API.Dto.McdfShare;

namespace MareSynchronosServer.Hubs;

public partial class MareHub
{
    private const int MaxEnvelopesPerShare = 2000;
    private const int MaxSharesPerEnvelopeRequest = 200;
    private const int MaxRecipientsPerKeyRequest = 500;

    [Authorize(Policy = "Identified")]
    public async Task<bool> McdfShareKeyPublish(byte[] publicKey)
    {
        _logger.LogCallInfo();

        if (publicKey is not { Length: McdfShareFormats.PublicKeyLength } || publicKey.All(b => b == 0)) return false;

        var existing = await DbContext.UserShareKeys.SingleOrDefaultAsync(k => k.UserUID == UserUID).ConfigureAwait(false);
        if (existing != null && existing.PublicKey.AsSpan().SequenceEqual(publicKey)) return true;

        if (existing == null)
        {
            existing = new UserShareKey { UserUID = UserUID };
            DbContext.UserShareKeys.Add(existing);
        }

        existing.PublicKey = publicKey;
        existing.UpdatedUtc = DateTime.UtcNow;
        await DbContext.SaveChangesAsync().ConfigureAwait(false);
        return true;
    }

    [Authorize(Policy = "Identified")]
    public async Task<List<McdfRecipientKeyDto>> McdfShareGetRecipientKeys(McdfRecipientKeysRequestDto dto)
    {
        _logger.LogCallInfo();

        var individuals = NormalizeIdentifiers(dto?.Individuals);
        var syncshells = NormalizeIdentifiers(dto?.Syncshells);
        if (individuals.Length > MaxRecipientsPerKeyRequest || syncshells.Length > MaxRecipientsPerKeyRequest) return [];

        var ownSyncshells = await DbContext.GroupPairs.AsNoTracking()
            .Where(p => p.GroupUserUID == UserUID && syncshells.Contains(p.GroupGID.ToUpper()))
            .Select(p => p.GroupGID)
            .ToListAsync().ConfigureAwait(false);

        var keys = await DbContext.UserShareKeys.AsNoTracking()
            .Where(k => individuals.Contains(k.UserUID.ToUpper())
                || DbContext.GroupPairs.Any(p => p.GroupUserUID == k.UserUID && ownSyncshells.Contains(p.GroupGID)))
            .Select(k => new McdfRecipientKeyDto { Uid = k.UserUID, PublicKey = k.PublicKey })
            .ToListAsync().ConfigureAwait(false);

        return keys;
    }

    [Authorize(Policy = "Identified")]
    public async Task<McdfShareKeyStateDto> McdfShareGetKeyState(bool includeLegacy)
    {
        _logger.LogCallInfo();

        var shares = await DbContext.McdfShares.AsNoTracking()
            .Where(s => s.OwnerUID == UserUID && (includeLegacy || s.Format == McdfShareFormats.EndToEnd || s.Salt.Length == 0))
            .Select(s => new
            {
                s.Id,
                s.Format,
                s.Salt,
                Individuals = s.AllowedIndividuals.Select(a => a.AllowedIndividualUid).ToList(),
                Syncshells = s.AllowedSyncshells.Select(a => a.AllowedGroupGid).ToList(),
            })
            .AsSplitQuery()
            .ToListAsync().ConfigureAwait(false);
        if (shares.Count == 0) return new McdfShareKeyStateDto();

        var shareIds = shares.Select(s => s.Id).ToList();
        var envelopes = await DbContext.McdfShareEnvelopes.AsNoTracking()
            .Where(e => shareIds.Contains(e.ShareId))
            .ToListAsync().ConfigureAwait(false);
        var envelopesByShare = envelopes.ToLookup(e => e.ShareId);

        var gids = shares.SelectMany(s => s.Syncshells).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var members = await DbContext.GroupPairs.AsNoTracking()
            .Where(p => gids.Contains(p.GroupGID.ToUpper()))
            .Select(p => new { Gid = p.GroupGID.ToUpper(), Uid = p.GroupUserUID.ToUpper() })
            .ToListAsync().ConfigureAwait(false);
        var membersByGid = members.ToLookup(m => m.Gid, m => m.Uid, StringComparer.OrdinalIgnoreCase);

        var ownUid = NormalizeUid(UserUID);
        var recipients = shares.SelectMany(s => s.Individuals)
            .Concat(members.Select(m => m.Uid))
            .Append(ownUid)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var keys = await DbContext.UserShareKeys.AsNoTracking()
            .Where(k => recipients.Contains(k.UserUID.ToUpper()))
            .Select(k => new { k.UserUID, k.User.Alias, k.PublicKey })
            .ToListAsync().ConfigureAwait(false);
        var keysByUid = keys.ToDictionary(k => NormalizeUid(k.UserUID), k => (k.UserUID, k.Alias, k.PublicKey, KeyId: ComputeKeyId(k.PublicKey)), StringComparer.OrdinalIgnoreCase);

        var state = new McdfShareKeyStateDto();
        var pending = new Dictionary<string, McdfSharePendingAccessDto>(StringComparer.OrdinalIgnoreCase);
        foreach (var share in shares)
        {
            var shareEnvelopes = envelopesByShare[share.Id].ToDictionary(e => e.RecipientUid, StringComparer.OrdinalIgnoreCase);
            shareEnvelopes.TryGetValue(ownUid, out var ownEnvelope);
            state.Shares.Add(new McdfShareOwnKeyDto
            {
                ShareId = share.Id,
                Format = share.Format,
                Salt = share.Salt,
                Envelope = MapEnvelope(ownEnvelope),
            });

            var syncshellsByMember = share.Syncshells
                .SelectMany(gid => membersByGid[gid].Select(uid => (uid, gid)))
                .ToLookup(m => m.uid, m => m.gid, StringComparer.OrdinalIgnoreCase);
            var allowed = share.Individuals.Concat(syncshellsByMember.Select(m => m.Key)).Append(ownUid).Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (var uid in allowed)
            {
                if (!keysByUid.TryGetValue(uid, out var key)) continue;
                if (shareEnvelopes.TryGetValue(uid, out var envelope) && envelope.KeyId.AsSpan().SequenceEqual(key.KeyId)) continue;

                if (!pending.TryGetValue(uid, out var entry))
                {
                    entry = new McdfSharePendingAccessDto { Uid = key.UserUID, Alias = key.Alias ?? string.Empty, PublicKey = key.PublicKey };
                    pending[uid] = entry;
                }

                entry.ShareIds.Add(share.Id);
                entry.Syncshells = entry.Syncshells.Union(syncshellsByMember[uid], StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        state.Pending = pending.Values.ToList();
        return state;
    }

    [Authorize(Policy = "Identified")]
    public async Task<bool> McdfShareAddEnvelopes(List<McdfShareEnvelopesRequestDto> requests)
    {
        _logger.LogCallInfo();

        if (requests is not { Count: > 0 and <= MaxSharesPerEnvelopeRequest }) return false;
        if (requests.Exists(r => !EnvelopesAreWellFormed(r?.Envelopes))) return false;

        var ids = requests.Select(r => r.ShareId).Distinct().ToList();
        if (ids.Count != requests.Count) return false;

        var shares = await DbContext.McdfShares.AsNoTracking()
            .Where(s => ids.Contains(s.Id) && s.OwnerUID == UserUID)
            .Select(s => new
            {
                s.Id,
                s.Description,
                NeedsEnvelope = s.Format == McdfShareFormats.EndToEnd || s.Salt.Length == 0,
                Individuals = s.AllowedIndividuals.Select(a => a.AllowedIndividualUid).ToList(),
                Syncshells = s.AllowedSyncshells.Select(a => a.AllowedGroupGid).ToList(),
            })
            .AsSplitQuery()
            .ToDictionaryAsync(s => s.Id).ConfigureAwait(false);
        if (shares.Count != ids.Count) return false;

        var existing = await DbContext.McdfShareEnvelopes.Where(e => ids.Contains(e.ShareId)).ToListAsync().ConfigureAwait(false);
        var notify = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var request in requests)
        {
            var share = shares[request.ShareId];
            var allowed = await GetAllowedRecipientsAsync(share.Individuals, share.Syncshells).ConfigureAwait(false);
            foreach (var dto in request.Envelopes.Where(e => allowed.Contains(e.RecipientUid.Trim())))
            {
                var uid = NormalizeUid(dto.RecipientUid);
                var row = existing.Find(e => e.ShareId == share.Id && string.Equals(e.RecipientUid, uid, StringComparison.Ordinal));
                if (row == null)
                {
                    row = new McdfShareEnvelope { ShareId = share.Id, RecipientUid = uid };
                    existing.Add(row);
                    DbContext.McdfShareEnvelopes.Add(row);
                }

                row.KeyId = dto.KeyId;
                row.Data = dto.Data;
                if (share.NeedsEnvelope) notify.Add(uid);
            }
        }

        await DbContext.SaveChangesAsync().ConfigureAwait(false);

        notify.Remove(UserUID);
        if (notify.Count > 0)
        {
            var uids = await DbContext.Users.AsNoTracking()
                .Where(u => notify.Contains(u.UID.ToUpper()))
                .Select(u => u.UID)
                .ToListAsync().ConfigureAwait(false);
            await Clients.Users(uids).Client_McdfShareReceived(UserUID, shares[requests[0].ShareId].Description).ConfigureAwait(false);
        }

        return true;
    }

    private static bool EnvelopesAreWellFormed(List<McdfShareEnvelopeDto> envelopes)
        => envelopes is { Count: <= MaxEnvelopesPerShare }
            && envelopes.TrueForAll(e => e is { KeyId.Length: McdfShareFormats.KeyIdLength, Data.Length: McdfShareFormats.EnvelopeLength }
                && !string.IsNullOrWhiteSpace(e.RecipientUid))
            && envelopes.Select(e => NormalizeUid(e.RecipientUid)).Distinct(StringComparer.Ordinal).Count() == envelopes.Count;

    private async Task<HashSet<string>> GetAllowedRecipientsAsync(IEnumerable<string> individuals, IEnumerable<string> syncshells)
    {
        var gids = syncshells.Select(NormalizeGroup).ToList();
        var members = gids.Count == 0
            ? []
            : await DbContext.GroupPairs.AsNoTracking()
                .Where(p => gids.Contains(p.GroupGID.ToUpper()))
                .Select(p => p.GroupUserUID)
                .ToListAsync().ConfigureAwait(false);

        var allowed = new HashSet<string>(individuals, StringComparer.OrdinalIgnoreCase) { UserUID };
        allowed.UnionWith(members);
        return allowed;
    }

    private static void SyncEnvelopes(McdfShare share, IReadOnlyCollection<McdfShareEnvelopeDto> provided, HashSet<string> allowed)
    {
        foreach (var revoked in share.Envelopes.Where(e => !allowed.Contains(e.RecipientUid)).ToList())
        {
            share.Envelopes.Remove(revoked);
        }

        foreach (var dto in provided.Where(e => allowed.Contains(e.RecipientUid.Trim())))
        {
            var uid = NormalizeUid(dto.RecipientUid);
            var row = share.Envelopes.FirstOrDefault(e => string.Equals(e.RecipientUid, uid, StringComparison.Ordinal));
            if (row == null)
            {
                row = new McdfShareEnvelope { ShareId = share.Id, RecipientUid = uid };
                share.Envelopes.Add(row);
            }

            row.KeyId = dto.KeyId;
            row.Data = dto.Data;
        }
    }

    private async Task<HashSet<Guid>> GetOwnEnvelopeShareIdsAsync()
    {
        var uid = NormalizeUid(UserUID);
        var ids = await DbContext.McdfShareEnvelopes.AsNoTracking()
            .Where(e => e.RecipientUid == uid)
            .Select(e => e.ShareId)
            .ToListAsync().ConfigureAwait(false);
        return [.. ids];
    }

    private static McdfShareEnvelopeDto MapEnvelope(McdfShareEnvelope envelope)
        => envelope == null ? null : new McdfShareEnvelopeDto { RecipientUid = envelope.RecipientUid, KeyId = envelope.KeyId, Data = envelope.Data };

    private static byte[] ComputeKeyId(byte[] publicKey) => SHA256.HashData(publicKey)[..McdfShareFormats.KeyIdLength];

    private static string[] NormalizeIdentifiers(IEnumerable<string> values)
        => (values ?? []).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim().ToUpperInvariant()).Distinct(StringComparer.Ordinal).ToArray();
}
