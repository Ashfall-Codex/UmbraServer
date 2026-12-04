using MareSynchronosShared.Data;
using Microsoft.EntityFrameworkCore;

namespace MareSynchronosServer.Utils;

/// Requêtes de paires partagées entre le hub et les services hors hub (administration des syncshells).
public static class PairQueries
{
    public static async Task<List<PausedEntry>> GetAllPairedClientsWithPauseStateAsync(MareDbContext db, string uid)
    {
        // Pairs directes : LEFT JOIN sur user_permission_sets pour récupérer l'état de pause de chaque côté
        var directQuery = await (from userPair in db.ClientPairs.AsNoTracking()
                                 join otherUserPair in db.ClientPairs.AsNoTracking() on userPair.OtherUserUID equals otherUserPair.UserUID
                                 join ownPerm in db.Permissions.AsNoTracking()
                                     on new { U = userPair.UserUID, O = userPair.OtherUserUID }
                                     equals new { U = ownPerm.UserUID, O = ownPerm.OtherUserUID } into ownLeft
                                 from ownPerm in ownLeft.DefaultIfEmpty()
                                 join otherPerm in db.Permissions.AsNoTracking()
                                     on new { U = otherUserPair.UserUID, O = otherUserPair.OtherUserUID }
                                     equals new { U = otherPerm.UserUID, O = otherPerm.OtherUserUID } into otherLeft
                                 from otherPerm in otherLeft.DefaultIfEmpty()
                                 where otherUserPair.OtherUserUID == uid && userPair.UserUID == uid
                                 select new
                                 {
                                     UID = Convert.ToString(userPair.OtherUserUID),
                                     GID = "DIRECT",
                                     PauseStateSelf = ownPerm != null && ownPerm.IsPaused,
                                     PauseStateOther = otherPerm != null && otherPerm.IsPaused,
                                 }).ToListAsync().ConfigureAwait(false);

        // Pairs via syncshell : LEFT JOIN sur group_pair_preferred_permissions pour chaque côté + état pause group
        var groupQuery = await (from userGroupPair in db.GroupPairs.AsNoTracking()
                                join otherGroupPair in db.GroupPairs.AsNoTracking() on userGroupPair.GroupGID equals otherGroupPair.GroupGID
                                join g in db.Groups.AsNoTracking() on userGroupPair.GroupGID equals g.GID
                                join ownGroupPrefs in db.GroupPairPreferredPermissions.AsNoTracking()
                                    on new { U = userGroupPair.GroupUserUID, G = userGroupPair.GroupGID }
                                    equals new { U = ownGroupPrefs.UserUID, G = ownGroupPrefs.GroupGID } into ownGroupLeft
                                from ownGroupPrefs in ownGroupLeft.DefaultIfEmpty()
                                join otherGroupPrefs in db.GroupPairPreferredPermissions.AsNoTracking()
                                    on new { U = otherGroupPair.GroupUserUID, G = otherGroupPair.GroupGID }
                                    equals new { U = otherGroupPrefs.UserUID, G = otherGroupPrefs.GroupGID } into otherGroupLeft
                                from otherGroupPrefs in otherGroupLeft.DefaultIfEmpty()
                                join ownMemberPerm in db.Permissions.AsNoTracking()
                                    on new { U = userGroupPair.GroupUserUID, O = otherGroupPair.GroupUserUID }
                                    equals new { U = ownMemberPerm.UserUID, O = ownMemberPerm.OtherUserUID } into ownMemberLeft
                                from ownMemberPerm in ownMemberLeft.DefaultIfEmpty()
                                join otherMemberPerm in db.Permissions.AsNoTracking()
                                    on new { U = otherGroupPair.GroupUserUID, O = userGroupPair.GroupUserUID }
                                    equals new { U = otherMemberPerm.UserUID, O = otherMemberPerm.OtherUserUID } into otherMemberLeft
                                from otherMemberPerm in otherMemberLeft.DefaultIfEmpty()
                                where userGroupPair.GroupUserUID == uid && otherGroupPair.GroupUserUID != uid
                                select new
                                {
                                    UID = Convert.ToString(otherGroupPair.GroupUserUID),
                                    GID = Convert.ToString(otherGroupPair.GroupGID),
                                    PauseStateSelf = (ownGroupPrefs != null && ownGroupPrefs.IsPaused) || g.IsPaused || (ownMemberPerm != null && ownMemberPerm.IsPaused),
                                    PauseStateOther = (otherGroupPrefs != null && otherGroupPrefs.IsPaused) || g.IsPaused || (otherMemberPerm != null && otherMemberPerm.IsPaused),
                                }).ToListAsync().ConfigureAwait(false);

        var query = directQuery.Concat(groupQuery).ToList();

        return query.GroupBy(g => g.UID, g => (g.GID, g.PauseStateSelf, g.PauseStateOther),
            (key, g) => new PausedEntry
            {
                UID = key,
                PauseStates = g.Select(p => new PauseState() { GID = string.Equals(p.GID, "DIRECT", StringComparison.Ordinal) ? null : p.GID, IsSelfPaused = p.PauseStateSelf, IsOtherPaused = p.PauseStateOther })
                .ToList(),
            }, StringComparer.Ordinal).ToList();
    }
}
