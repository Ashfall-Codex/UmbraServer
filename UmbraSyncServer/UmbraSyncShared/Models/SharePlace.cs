using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace MareSynchronosShared.Models;

public class SharePlace
{
    [Key]
    public Guid Id { get; set; }
    [MaxLength(10)]
    public string OwnerUID { get; set; } = string.Empty;
    public User Owner { get; set; } = null!;
    public int Kind { get; set; }
    [MaxLength(64)]
    public string Name { get; set; } = string.Empty;
    public bool IsActive { get; set; }
    public bool FurnitureEnabled { get; set; }
    public bool NpcEnabled { get; set; }
    public bool DecorEnabled { get; set; }
    public int Audience { get; set; }
    public bool EditorsCanEditNpcs { get; set; }
    public bool EditorsCanEditDecors { get; set; }
    public uint ServerId { get; set; }
    public uint MapId { get; set; }
    public uint TerritoryId { get; set; }
    public uint DivisionId { get; set; }
    public uint WardId { get; set; }
    public uint HouseId { get; set; }
    public uint RoomId { get; set; }
    public bool HasStageLocation { get; set; }
    public long StageWorldId { get; set; }
    public int StageTerritoryId { get; set; }
    public int StageWardId { get; set; }
    public int StageDivisionId { get; set; }
    public int StageHouseId { get; set; }
    public int StageRoomId { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? UpdatedUtc { get; set; }
    public ICollection<SharePlaceAllowedUser> AllowedIndividuals { get; set; } = new HashSet<SharePlaceAllowedUser>();
    public ICollection<SharePlaceAllowedGroup> AllowedSyncshells { get; set; } = new HashSet<SharePlaceAllowedGroup>();
    public ICollection<SharePlaceAllowedEditor> AllowedEditors { get; set; } = new HashSet<SharePlaceAllowedEditor>();
}

public class SharePlaceAllowedUser
{
    public Guid PlaceId { get; set; }
    public SharePlace Place { get; set; } = null!;
    [MaxLength(10)]
    public string AllowedIndividualUid { get; set; } = string.Empty;
}

public class SharePlaceAllowedGroup
{
    public Guid PlaceId { get; set; }
    public SharePlace Place { get; set; } = null!;
    [MaxLength(20)]
    public string AllowedGroupGid { get; set; } = string.Empty;
}

public class SharePlaceAllowedEditor
{
    public Guid PlaceId { get; set; }
    public SharePlace Place { get; set; } = null!;
    [MaxLength(10)]
    public string EditorUid { get; set; } = string.Empty;
}
