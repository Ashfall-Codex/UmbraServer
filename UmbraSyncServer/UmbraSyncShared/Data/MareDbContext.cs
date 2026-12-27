using MareSynchronosShared.Models;
using Microsoft.EntityFrameworkCore;

namespace MareSynchronosShared.Data;

public class MareDbContext : DbContext
{
#if DEBUG
    public MareDbContext() { }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        if (optionsBuilder.IsConfigured)
        {
            base.OnConfiguring(optionsBuilder);
            return;
        }

        optionsBuilder.UseNpgsql("Host=localhost;Port=5432;Database=mare;Username=postgres", builder =>
        {
            builder.MigrationsHistoryTable("_efmigrationshistory", "public");
            builder.MigrationsAssembly("UmbraSyncShared");
        }).UseSnakeCaseNamingConvention();
        optionsBuilder.EnableThreadSafetyChecks(false);

        base.OnConfiguring(optionsBuilder);
    }
#endif

    public MareDbContext(DbContextOptions<MareDbContext> options) : base(options)
    {
    }

    public DbSet<Auth> Auth { get; set; }
    public DbSet<BannedRegistrations> BannedRegistrations { get; set; }
    public DbSet<Banned> BannedUsers { get; set; }
    public DbSet<ClientPair> ClientPairs { get; set; }
    public DbSet<UserBlock> UserBlocks { get; set; }
    public DbSet<FileCache> Files { get; set; }
    public DbSet<FileBc7Conversion> FileBc7Conversions { get; set; }
    public DbSet<ForbiddenUploadEntry> ForbiddenUploadEntries { get; set; }
    public DbSet<GroupBan> GroupBans { get; set; }
    public DbSet<GroupPair> GroupPairs { get; set; }
    public DbSet<Group> Groups { get; set; }
    public DbSet<GroupTempInvite> GroupTempInvites { get; set; }
    public DbSet<AutoDetectSchedule> AutoDetectSchedules { get; set; }
    public DbSet<LodeStoneAuth> LodeStoneAuth { get; set; }
    public DbSet<UserProfileData> UserProfileData { get; set; }
    public DbSet<CharacterRpProfileData> CharacterRpProfiles { get; set; }
    public DbSet<UserProfileDataReport> UserProfileReports { get; set; }
    public DbSet<User> Users { get; set; }
    public DbSet<Slot> Slots { get; set; }
    public DbSet<CharaData> CharaData { get; set; }
    public DbSet<CharaDataFile> CharaDataFiles { get; set; }
    public DbSet<CharaDataFileSwap> CharaDataFileSwaps { get; set; }
    public DbSet<CharaDataOriginalFile> CharaDataOriginalFiles { get; set; }
    public DbSet<CharaDataPose> CharaDataPoses { get; set; }
    public DbSet<CharaDataAllowance> CharaDataAllowances { get; set; }
    public DbSet<McdfShare> McdfShares { get; set; }
    public DbSet<McdfShareAllowedUser> McdfShareAllowedUsers { get; set; }
    public DbSet<McdfShareAllowedGroup> McdfShareAllowedGroups { get; set; }
    public DbSet<McdfShareEnvelope> McdfShareEnvelopes { get; set; }
    public DbSet<UserShareKey> UserShareKeys { get; set; }
    public DbSet<GroupProfile> GroupProfiles { get; set; }
    public DbSet<HousingShare> HousingShares { get; set; }
    public DbSet<HousingShareAllowedUser> HousingShareAllowedUsers { get; set; }
    public DbSet<HousingShareAllowedGroup> HousingShareAllowedGroups { get; set; }
    public DbSet<HousingScenario> HousingScenarios { get; set; }
    public DbSet<HousingScenarioAllowedUser> HousingScenarioAllowedUsers { get; set; }
    public DbSet<HousingScenarioAllowedGroup> HousingScenarioAllowedGroups { get; set; }
    public DbSet<HousingScenarioAllowedEditor> HousingScenarioAllowedEditors { get; set; }
    public DbSet<StageShare> StageShares { get; set; }
    public DbSet<SharePlace> SharePlaces { get; set; }
    public DbSet<SharePlaceAllowedUser> SharePlaceAllowedUsers { get; set; }
    public DbSet<SharePlaceAllowedGroup> SharePlaceAllowedGroups { get; set; }
    public DbSet<SharePlaceAllowedEditor> SharePlaceAllowedEditors { get; set; }
    public DbSet<StageShareAllowedUser> StageShareAllowedUsers { get; set; }
    public DbSet<StageShareAllowedGroup> StageShareAllowedGroups { get; set; }
    public DbSet<DecorCatalogEntry> DecorCatalogEntries { get; set; }
    public DbSet<DecorCatalogFavorite> DecorCatalogFavorites { get; set; }
    public DbSet<DecorCatalogReport> DecorCatalogReports { get; set; }
    public DbSet<Establishment> Establishments { get; set; }
    public DbSet<EstablishmentEvent> EstablishmentEvents { get; set; }
    public DbSet<EstablishmentAffiliation> EstablishmentAffiliations { get; set; }
    public DbSet<WildRpAnnouncement> WildRpAnnouncements { get; set; }
    public DbSet<UserPermissionSet> Permissions { get; set; }
    public DbSet<UserDefaultPreferredPermission> UserDefaultPreferredPermissions { get; set; }
    public DbSet<GroupPairPreferredPermission> GroupPairPreferredPermissions { get; set; }

    protected override void OnModelCreating(ModelBuilder mb)
    {
        ConfigureCoreEntities(mb);
        ConfigureGroupEntities(mb);
        ConfigureUserProfileEntities(mb);
        ConfigureCharaDataEntities(mb);
        ConfigureMcdfShareEntities(mb);
        ConfigureSlotEntities(mb);
        ConfigureHousingShareEntities(mb);
        ConfigureHousingScenarioEntities(mb);
        ConfigureStageShareEntities(mb);
        ConfigureSharePlaceEntities(mb);
        ConfigureDecorCatalogEntities(mb);
        ConfigureEstablishmentEntities(mb);
        ConfigureWildRpEntities(mb);
        ConfigurePermissionEntities(mb);
    }

    private static void ConfigurePermissionEntities(ModelBuilder mb)
    {
        mb.Entity<UserPermissionSet>().ToTable("user_permission_sets");
        mb.Entity<UserPermissionSet>().HasKey(u => new { u.UserUID, u.OtherUserUID });
        mb.Entity<UserPermissionSet>().HasIndex(u => u.UserUID);
        mb.Entity<UserPermissionSet>().HasIndex(u => u.OtherUserUID);
        mb.Entity<UserPermissionSet>().HasOne(u => u.User).WithMany().HasForeignKey(u => u.UserUID).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<UserPermissionSet>().HasOne(u => u.OtherUser).WithMany().HasForeignKey(u => u.OtherUserUID).OnDelete(DeleteBehavior.Cascade);

        mb.Entity<UserDefaultPreferredPermission>().ToTable("user_default_preferred_permissions");
        mb.Entity<UserDefaultPreferredPermission>().HasKey(u => u.UserUID);
        mb.Entity<UserDefaultPreferredPermission>().HasOne(u => u.User).WithOne().HasForeignKey<UserDefaultPreferredPermission>(u => u.UserUID).OnDelete(DeleteBehavior.Cascade);

        mb.Entity<GroupPairPreferredPermission>().ToTable("group_pair_preferred_permissions");
        mb.Entity<GroupPairPreferredPermission>().HasKey(g => new { g.UserUID, g.GroupGID });
        mb.Entity<GroupPairPreferredPermission>().HasIndex(g => g.GroupGID);
        mb.Entity<GroupPairPreferredPermission>().HasIndex(g => g.UserUID);
        mb.Entity<GroupPairPreferredPermission>().HasOne(g => g.Group).WithMany().HasForeignKey(g => g.GroupGID).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<GroupPairPreferredPermission>().HasOne(g => g.User).WithMany().HasForeignKey(g => g.UserUID).OnDelete(DeleteBehavior.Cascade);
    }

    private static void ConfigureSlotEntities(ModelBuilder mb)
    {
        mb.Entity<Slot>().ToTable("slots");
        mb.Entity<Slot>().HasIndex(s => s.GroupGID);
        mb.Entity<Slot>().HasIndex(s => new { s.ServerId, s.TerritoryId, s.WardId, s.PlotId });
    }

    private static void ConfigureCoreEntities(ModelBuilder mb)
    {
        mb.Entity<Auth>().ToTable("auth");
        mb.Entity<User>().ToTable("users");
        mb.Entity<FileCache>().ToTable("file_caches");
        mb.Entity<FileCache>().HasIndex(c => c.UploaderUID);
        mb.Entity<FileCache>().HasOne(c => c.Uploader).WithMany().HasForeignKey(c => c.UploaderUID).OnDelete(DeleteBehavior.SetNull);
        mb.Entity<FileCache>().HasIndex(c => c.S3Confirmed);
        mb.Entity<FileCache>().Property(c => c.S3Confirmed).HasDefaultValue(false);
        mb.Entity<FileCache>().Property(c => c.S3ConfirmedAt).HasColumnType("timestamp with time zone");
        mb.Entity<FileCache>().HasIndex(c => c.Blake3Hash);
        mb.Entity<FileBc7Conversion>().ToTable("file_bc7_conversions");
        mb.Entity<FileBc7Conversion>().HasKey(c => c.SourceHash);
        mb.Entity<FileBc7Conversion>().HasIndex(c => c.State);
        mb.Entity<FileBc7Conversion>().HasIndex(c => c.AlternateHash);
        mb.Entity<FileBc7Conversion>().Property(c => c.UpdatedAt).HasColumnType("timestamp with time zone");
        mb.Entity<ClientPair>().ToTable("client_pairs");
        mb.Entity<ClientPair>().HasKey(u => new { u.UserUID, u.OtherUserUID });
        mb.Entity<ClientPair>().HasIndex(c => c.UserUID);
        mb.Entity<ClientPair>().HasIndex(c => c.OtherUserUID);
        mb.Entity<UserBlock>().ToTable("user_blocks");
        mb.Entity<UserBlock>().HasKey(u => new { u.UserUID, u.BlockedUserUID });
        mb.Entity<UserBlock>().HasIndex(c => c.BlockedUserUID);
        mb.Entity<UserBlock>().HasOne(b => b.User).WithMany().HasForeignKey(b => b.UserUID).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<UserBlock>().HasOne(b => b.BlockedUser).WithMany().HasForeignKey(b => b.BlockedUserUID).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<ForbiddenUploadEntry>().ToTable("forbidden_upload_entries");
        mb.Entity<Banned>().ToTable("banned_users");
        mb.Entity<LodeStoneAuth>().ToTable("lodestone_auth");
        mb.Entity<BannedRegistrations>().ToTable("banned_registrations");
    }

    private static void ConfigureGroupEntities(ModelBuilder mb)
    {
        mb.Entity<Group>().ToTable("groups");
        mb.Entity<Group>().HasIndex(c => c.OwnerUID);
        mb.Entity<AutoDetectSchedule>().ToTable("autodetect_schedules");
        mb.Entity<AutoDetectSchedule>().HasKey(s => s.GroupGID);
        mb.Entity<AutoDetectSchedule>().HasOne<Group>().WithOne().HasForeignKey<AutoDetectSchedule>(s => s.GroupGID).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<GroupPair>().ToTable("group_pairs");
        mb.Entity<GroupPair>().HasKey(u => new { u.GroupGID, u.GroupUserUID });
        mb.Entity<GroupPair>().HasIndex(c => c.GroupUserUID);
        mb.Entity<GroupPair>().HasIndex(c => c.GroupGID);
        mb.Entity<GroupBan>().ToTable("group_bans");
        mb.Entity<GroupBan>().HasKey(u => new { u.GroupGID, u.BannedUserUID });
        mb.Entity<GroupBan>().HasIndex(c => c.BannedUserUID);
        mb.Entity<GroupBan>().HasIndex(c => c.GroupGID);
        mb.Entity<GroupTempInvite>().ToTable("group_temp_invites");
        mb.Entity<GroupTempInvite>().HasKey(u => new { u.GroupGID, u.Invite });
        mb.Entity<GroupTempInvite>().HasIndex(c => c.GroupGID);
        mb.Entity<GroupTempInvite>().HasIndex(c => c.Invite);
        mb.Entity<GroupProfile>().ToTable("group_profiles");
        mb.Entity<GroupProfile>().HasKey(p => p.GroupGID);
        mb.Entity<GroupProfile>().HasOne(p => p.Group).WithOne().HasForeignKey<GroupProfile>(p => p.GroupGID).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<GroupProfile>().Property(p => p.Description).HasColumnType("text");
        mb.Entity<GroupProfile>().Property(p => p.Tags).HasColumnType("text[]");
        mb.Entity<GroupProfile>().Property(p => p.Base64ProfileImage).HasColumnType("text");
        mb.Entity<GroupProfile>().Property(p => p.Base64BannerImage).HasColumnType("text");
        mb.Entity<GroupProfile>().Property(p => p.BorderColor).HasMaxLength(9);
    }

    private static void ConfigureUserProfileEntities(ModelBuilder mb)
    {
        mb.Entity<UserProfileData>().ToTable("user_profile_data");
        mb.Entity<UserProfileData>().HasKey(c => c.UserUID);
        mb.Entity<CharacterRpProfileData>().ToTable("character_rp_profiles");
        mb.Entity<CharacterRpProfileData>().HasKey(c => c.Id);
        mb.Entity<CharacterRpProfileData>().HasIndex(c => new { c.UserUID, c.CharacterName, c.WorldId }).IsUnique();
        mb.Entity<UserProfileDataReport>().ToTable("user_profile_data_reports");
    }

    private static void ConfigureCharaDataEntities(ModelBuilder mb)
    {
        mb.Entity<CharaData>().ToTable("chara_data");
        mb.Entity<CharaData>()
            .HasMany(p => p.Poses)
            .WithOne(c => c.Parent)
            .HasForeignKey(c => new { c.ParentId, c.ParentUploaderUID });
        mb.Entity<CharaData>()
            .HasMany(p => p.Files)
            .WithOne(c => c.Parent)
            .HasForeignKey(c => new { c.ParentId, c.ParentUploaderUID });
        mb.Entity<CharaData>()
            .HasMany(p => p.OriginalFiles)
            .WithOne(p => p.Parent)
            .HasForeignKey(p => new { p.ParentId, p.ParentUploaderUID });
        mb.Entity<CharaData>()
            .HasMany(p => p.AllowedIndividiuals)
            .WithOne(p => p.Parent)
            .HasForeignKey(p => new { p.ParentId, p.ParentUploaderUID });
        mb.Entity<CharaData>()
            .HasMany(p => p.FileSwaps)
            .WithOne(p => p.Parent)
            .HasForeignKey(p => new { p.ParentId, p.ParentUploaderUID });
        mb.Entity<CharaData>().HasKey(p => new { p.Id, p.UploaderUID });
        mb.Entity<CharaData>().HasIndex(p => p.UploaderUID);
        mb.Entity<CharaData>().HasIndex(p => p.Id);
        mb.Entity<CharaDataFile>().ToTable("chara_data_files");
        mb.Entity<CharaDataFile>().HasKey(c => new { c.ParentId, c.ParentUploaderUID, c.GamePath });
        mb.Entity<CharaDataFile>().HasIndex(c => c.ParentId);
        mb.Entity<CharaDataFile>().HasOne(f => f.FileCache).WithMany().HasForeignKey(f => f.FileCacheHash).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<CharaDataFileSwap>().ToTable("chara_data_file_swaps");
        mb.Entity<CharaDataFileSwap>().HasKey(c => new { c.ParentId, c.ParentUploaderUID, c.GamePath });
        mb.Entity<CharaDataFileSwap>().HasIndex(c => c.ParentId);
        mb.Entity<CharaDataPose>().ToTable("chara_data_poses");
        mb.Entity<CharaDataPose>().Property(p => p.Id).ValueGeneratedOnAdd();
        mb.Entity<CharaDataPose>().HasKey(c => new { c.ParentId, c.ParentUploaderUID, c.Id });
        mb.Entity<CharaDataPose>().HasIndex(c => c.ParentId);
        mb.Entity<CharaDataOriginalFile>().ToTable("chara_data_orig_files");
        mb.Entity<CharaDataOriginalFile>().HasKey(c => new { c.ParentId, c.ParentUploaderUID, c.GamePath });
        mb.Entity<CharaDataOriginalFile>().HasIndex(c => c.ParentId);
        mb.Entity<CharaDataAllowance>().ToTable("chara_data_allowance");
        mb.Entity<CharaDataAllowance>().HasKey(c => new { c.ParentId, c.ParentUploaderUID, c.Id });
        mb.Entity<CharaDataAllowance>().Property(p => p.Id).ValueGeneratedOnAdd();
        mb.Entity<CharaDataAllowance>().HasIndex(c => c.ParentId);
        mb.Entity<CharaDataAllowance>().HasOne(u => u.AllowedGroup).WithMany().HasForeignKey(u => u.AllowedGroupGID).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<CharaDataAllowance>().HasOne(u => u.AllowedUser).WithMany().HasForeignKey(u => u.AllowedUserUID).OnDelete(DeleteBehavior.Cascade);
    }

    private static void ConfigureMcdfShareEntities(ModelBuilder mb)
    {
        mb.Entity<McdfShare>().ToTable("mcdf_shares");
        mb.Entity<McdfShare>().HasIndex(s => s.OwnerUID);
        mb.Entity<McdfShare>().HasOne(s => s.Owner).WithMany().HasForeignKey(s => s.OwnerUID).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<McdfShare>().Property(s => s.Description).HasColumnType("text");
        mb.Entity<McdfShare>().Property(s => s.CipherData).HasColumnType("bytea");
        mb.Entity<McdfShare>().Property(s => s.Nonce).HasColumnType("bytea");
        mb.Entity<McdfShare>().Property(s => s.Salt).HasColumnType("bytea");
        mb.Entity<McdfShare>().Property(s => s.Tag).HasColumnType("bytea");
        mb.Entity<McdfShare>().Property(s => s.IsFileBacked).HasColumnType("boolean").HasDefaultValue(false);
        mb.Entity<McdfShare>().Property(s => s.CipherLength).HasColumnType("bigint").HasDefaultValue(0L);
        mb.Entity<McdfShare>().Property(s => s.CreatedUtc).HasColumnType("timestamp with time zone");
        mb.Entity<McdfShare>().Property(s => s.UpdatedUtc).HasColumnType("timestamp with time zone");
        mb.Entity<McdfShare>().Property(s => s.ExpiresAtUtc).HasColumnType("timestamp with time zone");
        mb.Entity<McdfShare>().Property(s => s.DownloadCount).HasColumnType("integer");
        mb.Entity<McdfShare>().HasMany(s => s.AllowedIndividuals).WithOne(a => a.Share).HasForeignKey(a => a.ShareId).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<McdfShare>().HasMany(s => s.AllowedSyncshells).WithOne(a => a.Share).HasForeignKey(a => a.ShareId).OnDelete(DeleteBehavior.Cascade);

        mb.Entity<McdfShareAllowedUser>().ToTable("mcdf_share_allowed_users");
        mb.Entity<McdfShareAllowedUser>().HasKey(u => new { u.ShareId, u.AllowedIndividualUid });
        mb.Entity<McdfShareAllowedUser>().HasIndex(u => u.AllowedIndividualUid);

        mb.Entity<McdfShareAllowedGroup>().ToTable("mcdf_share_allowed_groups");
        mb.Entity<McdfShareAllowedGroup>().HasKey(g => new { g.ShareId, g.AllowedGroupGid });
        mb.Entity<McdfShareAllowedGroup>().HasIndex(g => g.AllowedGroupGid);

        mb.Entity<McdfShare>().Property(s => s.Format).HasColumnType("integer").HasDefaultValue(1);
        mb.Entity<McdfShare>().Property(s => s.DownloadBlocked).HasColumnType("boolean").HasDefaultValue(false);
        mb.Entity<McdfShare>().HasMany(s => s.Envelopes).WithOne(e => e.Share).HasForeignKey(e => e.ShareId).OnDelete(DeleteBehavior.Cascade);

        mb.Entity<McdfShareEnvelope>().ToTable("mcdf_share_envelopes");
        mb.Entity<McdfShareEnvelope>().HasKey(e => new { e.ShareId, e.RecipientUid });
        mb.Entity<McdfShareEnvelope>().HasIndex(e => e.RecipientUid);

        mb.Entity<UserShareKey>().ToTable("user_share_keys");
        mb.Entity<UserShareKey>().HasOne(k => k.User).WithOne().HasForeignKey<UserShareKey>(k => k.UserUID).OnDelete(DeleteBehavior.Cascade);
    }

    private static void ConfigureHousingShareEntities(ModelBuilder mb)
    {
        mb.Entity<HousingShare>().ToTable("housing_shares");
        mb.Entity<HousingShare>().HasIndex(s => s.OwnerUID);
        mb.Entity<HousingShare>().HasIndex(s => new { s.ServerId, s.TerritoryId, s.DivisionId, s.WardId, s.HouseId });
        mb.Entity<HousingShare>().HasOne(s => s.Owner).WithMany().HasForeignKey(s => s.OwnerUID).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<HousingShare>().Property(s => s.Description).HasColumnType("text");
        mb.Entity<HousingShare>().Property(s => s.ServerId).HasColumnType("bigint");
        mb.Entity<HousingShare>().Property(s => s.MapId).HasColumnType("bigint");
        mb.Entity<HousingShare>().Property(s => s.TerritoryId).HasColumnType("bigint");
        mb.Entity<HousingShare>().Property(s => s.DivisionId).HasColumnType("bigint");
        mb.Entity<HousingShare>().Property(s => s.WardId).HasColumnType("bigint");
        mb.Entity<HousingShare>().Property(s => s.HouseId).HasColumnType("bigint");
        mb.Entity<HousingShare>().Property(s => s.RoomId).HasColumnType("bigint");
        mb.Entity<HousingShare>().Property(s => s.CipherData).HasColumnType("bytea");
        mb.Entity<HousingShare>().Property(s => s.Nonce).HasColumnType("bytea");
        mb.Entity<HousingShare>().Property(s => s.Salt).HasColumnType("bytea");
        mb.Entity<HousingShare>().Property(s => s.Tag).HasColumnType("bytea");
        mb.Entity<HousingShare>().Property(s => s.CreatedUtc).HasColumnType("timestamp with time zone");
        mb.Entity<HousingShare>().Property(s => s.UpdatedUtc).HasColumnType("timestamp with time zone");
        mb.Entity<HousingShare>().HasMany(s => s.AllowedIndividuals).WithOne(a => a.Share).HasForeignKey(a => a.ShareId).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<HousingShare>().HasMany(s => s.AllowedSyncshells).WithOne(a => a.Share).HasForeignKey(a => a.ShareId).OnDelete(DeleteBehavior.Cascade);

        mb.Entity<HousingShareAllowedUser>().ToTable("housing_share_allowed_users");
        mb.Entity<HousingShareAllowedUser>().HasKey(u => new { u.ShareId, u.AllowedIndividualUid });
        mb.Entity<HousingShareAllowedUser>().HasIndex(u => u.AllowedIndividualUid);

        mb.Entity<HousingShareAllowedGroup>().ToTable("housing_share_allowed_groups");
        mb.Entity<HousingShareAllowedGroup>().HasKey(g => new { g.ShareId, g.AllowedGroupGid });
        mb.Entity<HousingShareAllowedGroup>().HasIndex(g => g.AllowedGroupGid);
    }

    private static void ConfigureDecorCatalogEntities(ModelBuilder mb)
    {
        mb.Entity<DecorCatalogEntry>().ToTable("decor_catalog_entries");
        mb.Entity<DecorCatalogEntry>().HasIndex(e => e.OwnerUID);
        mb.Entity<DecorCatalogEntry>().HasIndex(e => e.CreatedUtc);
        mb.Entity<DecorCatalogEntry>().HasIndex(e => e.DisplayCount);
        mb.Entity<DecorCatalogEntry>().HasOne(e => e.Owner).WithMany().HasForeignKey(e => e.OwnerUID).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<DecorCatalogEntry>().Property(e => e.Description).HasColumnType("text");
        mb.Entity<DecorCatalogEntry>().Property(e => e.PreviewImageBase64).HasColumnType("text");
        mb.Entity<DecorCatalogEntry>().Property(e => e.Content).HasColumnType("bytea");
        mb.Entity<DecorCatalogEntry>().Property(e => e.CreatedUtc).HasColumnType("timestamp with time zone");
        mb.Entity<DecorCatalogEntry>().Property(e => e.UpdatedUtc).HasColumnType("timestamp with time zone");
        mb.Entity<DecorCatalogEntry>().HasMany(e => e.Favorites).WithOne(f => f.Entry).HasForeignKey(f => f.EntryId).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<DecorCatalogEntry>().HasMany(e => e.Reports).WithOne(r => r.Entry).HasForeignKey(r => r.EntryId).OnDelete(DeleteBehavior.Cascade);

        mb.Entity<DecorCatalogFavorite>().ToTable("decor_catalog_favorites");
        mb.Entity<DecorCatalogFavorite>().HasKey(f => new { f.EntryId, f.UserUID });
        mb.Entity<DecorCatalogFavorite>().HasIndex(f => f.UserUID);
        mb.Entity<DecorCatalogFavorite>().HasOne(f => f.User).WithMany().HasForeignKey(f => f.UserUID).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<DecorCatalogFavorite>().Property(f => f.CreatedUtc).HasColumnType("timestamp with time zone");

        mb.Entity<DecorCatalogReport>().ToTable("decor_catalog_reports");
        mb.Entity<DecorCatalogReport>().HasIndex(r => r.ReportingUserUID);
        mb.Entity<DecorCatalogReport>().HasOne(r => r.ReportingUser).WithMany().HasForeignKey(r => r.ReportingUserUID).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<DecorCatalogReport>().Property(r => r.Reason).HasColumnType("text");
        mb.Entity<DecorCatalogReport>().Property(r => r.ReportDate).HasColumnType("timestamp with time zone");
    }

    private static void ConfigureSharePlaceEntities(ModelBuilder mb)
    {
        mb.Entity<SharePlace>().ToTable("share_places");
        mb.Entity<SharePlace>().HasIndex(p => p.OwnerUID);
        mb.Entity<SharePlace>().HasOne(p => p.Owner).WithMany().HasForeignKey(p => p.OwnerUID).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<SharePlace>().Property(p => p.ServerId).HasColumnType("bigint");
        mb.Entity<SharePlace>().Property(p => p.MapId).HasColumnType("bigint");
        mb.Entity<SharePlace>().Property(p => p.TerritoryId).HasColumnType("bigint");
        mb.Entity<SharePlace>().Property(p => p.DivisionId).HasColumnType("bigint");
        mb.Entity<SharePlace>().Property(p => p.WardId).HasColumnType("bigint");
        mb.Entity<SharePlace>().Property(p => p.HouseId).HasColumnType("bigint");
        mb.Entity<SharePlace>().Property(p => p.RoomId).HasColumnType("bigint");
        mb.Entity<SharePlace>().Property(p => p.CreatedUtc).HasColumnType("timestamp with time zone");
        mb.Entity<SharePlace>().Property(p => p.UpdatedUtc).HasColumnType("timestamp with time zone");
        mb.Entity<SharePlace>().HasMany(p => p.AllowedIndividuals).WithOne(a => a.Place).HasForeignKey(a => a.PlaceId).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<SharePlace>().HasMany(p => p.AllowedSyncshells).WithOne(a => a.Place).HasForeignKey(a => a.PlaceId).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<SharePlace>().HasMany(p => p.AllowedEditors).WithOne(a => a.Place).HasForeignKey(a => a.PlaceId).OnDelete(DeleteBehavior.Cascade);

        mb.Entity<SharePlaceAllowedUser>().ToTable("share_place_allowed_users");
        mb.Entity<SharePlaceAllowedUser>().HasKey(u => new { u.PlaceId, u.AllowedIndividualUid });
        mb.Entity<SharePlaceAllowedUser>().HasIndex(u => u.AllowedIndividualUid);

        mb.Entity<SharePlaceAllowedGroup>().ToTable("share_place_allowed_groups");
        mb.Entity<SharePlaceAllowedGroup>().HasKey(g => new { g.PlaceId, g.AllowedGroupGid });
        mb.Entity<SharePlaceAllowedGroup>().HasIndex(g => g.AllowedGroupGid);

        mb.Entity<SharePlaceAllowedEditor>().ToTable("share_place_allowed_editors");
        mb.Entity<SharePlaceAllowedEditor>().HasKey(e => new { e.PlaceId, e.EditorUid });
        mb.Entity<SharePlaceAllowedEditor>().HasIndex(e => e.EditorUid);

        mb.Entity<HousingShare>().HasOne(s => s.Place).WithMany().HasForeignKey(s => s.PlaceId).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<HousingScenario>().HasOne(s => s.Place).WithMany().HasForeignKey(s => s.PlaceId).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<StageShare>().HasOne(s => s.Place).WithMany().HasForeignKey(s => s.PlaceId).OnDelete(DeleteBehavior.Cascade);
    }

    private static void ConfigureStageShareEntities(ModelBuilder mb)
    {
        mb.Entity<StageShare>().ToTable("stage_shares");
        mb.Entity<StageShare>().HasIndex(s => s.OwnerUID);
        mb.Entity<StageShare>().HasIndex(s => new { s.WorldId, s.TerritoryId, s.WardId, s.DivisionId, s.HouseId, s.RoomId });
        mb.Entity<StageShare>().HasOne(s => s.Owner).WithMany().HasForeignKey(s => s.OwnerUID).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<StageShare>().Property(s => s.Description).HasColumnType("text");
        mb.Entity<StageShare>().Property(s => s.CipherData).HasColumnType("bytea");
        mb.Entity<StageShare>().Property(s => s.Nonce).HasColumnType("bytea");
        mb.Entity<StageShare>().Property(s => s.Salt).HasColumnType("bytea");
        mb.Entity<StageShare>().Property(s => s.Tag).HasColumnType("bytea");
        mb.Entity<StageShare>().Property(s => s.CreatedUtc).HasColumnType("timestamp with time zone");
        mb.Entity<StageShare>().Property(s => s.UpdatedUtc).HasColumnType("timestamp with time zone");
        mb.Entity<StageShare>().Property(s => s.ContentRevision).IsConcurrencyToken();
        mb.Entity<StageShare>().HasMany(s => s.AllowedIndividuals).WithOne(a => a.Share).HasForeignKey(a => a.ShareId).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<StageShare>().HasMany(s => s.AllowedSyncshells).WithOne(a => a.Share).HasForeignKey(a => a.ShareId).OnDelete(DeleteBehavior.Cascade);

        mb.Entity<StageShareAllowedUser>().ToTable("stage_share_allowed_users");
        mb.Entity<StageShareAllowedUser>().HasKey(u => new { u.ShareId, u.AllowedIndividualUid });
        mb.Entity<StageShareAllowedUser>().HasIndex(u => u.AllowedIndividualUid);

        mb.Entity<StageShareAllowedGroup>().ToTable("stage_share_allowed_groups");
        mb.Entity<StageShareAllowedGroup>().HasKey(g => new { g.ShareId, g.AllowedGroupGid });
        mb.Entity<StageShareAllowedGroup>().HasIndex(g => g.AllowedGroupGid);
    }

    private static void ConfigureHousingScenarioEntities(ModelBuilder mb)
    {
        mb.Entity<HousingScenario>().ToTable("housing_scenarios");
        mb.Entity<HousingScenario>().HasIndex(s => s.OwnerUID);
        mb.Entity<HousingScenario>().HasIndex(s => new { s.ServerId, s.TerritoryId, s.DivisionId, s.WardId, s.HouseId });
        mb.Entity<HousingScenario>().HasOne(s => s.Owner).WithMany().HasForeignKey(s => s.OwnerUID).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<HousingScenario>().Property(s => s.Description).HasColumnType("text");
        mb.Entity<HousingScenario>().Property(s => s.ServerId).HasColumnType("bigint");
        mb.Entity<HousingScenario>().Property(s => s.MapId).HasColumnType("bigint");
        mb.Entity<HousingScenario>().Property(s => s.TerritoryId).HasColumnType("bigint");
        mb.Entity<HousingScenario>().Property(s => s.DivisionId).HasColumnType("bigint");
        mb.Entity<HousingScenario>().Property(s => s.WardId).HasColumnType("bigint");
        mb.Entity<HousingScenario>().Property(s => s.HouseId).HasColumnType("bigint");
        mb.Entity<HousingScenario>().Property(s => s.RoomId).HasColumnType("bigint");
        mb.Entity<HousingScenario>().Property(s => s.CipherData).HasColumnType("bytea");
        mb.Entity<HousingScenario>().Property(s => s.Nonce).HasColumnType("bytea");
        mb.Entity<HousingScenario>().Property(s => s.Salt).HasColumnType("bytea");
        mb.Entity<HousingScenario>().Property(s => s.Tag).HasColumnType("bytea");
        mb.Entity<HousingScenario>().Property(s => s.CreatedUtc).HasColumnType("timestamp with time zone");
        mb.Entity<HousingScenario>().Property(s => s.UpdatedUtc).HasColumnType("timestamp with time zone");
        mb.Entity<HousingScenario>().Property(s => s.ContentRevision).IsConcurrencyToken();
        mb.Entity<HousingScenario>().HasMany(s => s.AllowedIndividuals).WithOne(a => a.Share).HasForeignKey(a => a.ShareId).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<HousingScenario>().HasMany(s => s.AllowedSyncshells).WithOne(a => a.Share).HasForeignKey(a => a.ShareId).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<HousingScenario>().HasMany(s => s.AllowedEditors).WithOne(a => a.Share).HasForeignKey(a => a.ShareId).OnDelete(DeleteBehavior.Cascade);

        mb.Entity<HousingScenarioAllowedUser>().ToTable("housing_scenario_allowed_users");
        mb.Entity<HousingScenarioAllowedUser>().HasKey(u => new { u.ShareId, u.AllowedIndividualUid });
        mb.Entity<HousingScenarioAllowedUser>().HasIndex(u => u.AllowedIndividualUid);

        mb.Entity<HousingScenarioAllowedGroup>().ToTable("housing_scenario_allowed_groups");
        mb.Entity<HousingScenarioAllowedGroup>().HasKey(g => new { g.ShareId, g.AllowedGroupGid });
        mb.Entity<HousingScenarioAllowedGroup>().HasIndex(g => g.AllowedGroupGid);

        mb.Entity<HousingScenarioAllowedEditor>().ToTable("housing_scenario_allowed_editors");
        mb.Entity<HousingScenarioAllowedEditor>().HasKey(e => new { e.ShareId, e.EditorUid });
        mb.Entity<HousingScenarioAllowedEditor>().HasIndex(e => e.EditorUid);
    }

    private static void ConfigureEstablishmentEntities(ModelBuilder mb)
    {
        mb.Entity<Establishment>().ToTable("establishments");
        mb.Entity<Establishment>().HasIndex(e => e.OwnerUID);
        mb.Entity<Establishment>().HasIndex(e => new { e.TerritoryId, e.LocationType });
        mb.Entity<Establishment>().HasOne(e => e.Owner).WithMany().HasForeignKey(e => e.OwnerUID).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<Establishment>().Property(e => e.Description).HasColumnType("text");
        mb.Entity<Establishment>().Property(e => e.Languages).HasColumnType("text[]");
        mb.Entity<Establishment>().Property(e => e.Tags).HasColumnType("text[]");
        mb.Entity<Establishment>().Property(e => e.CreatedUtc).HasColumnType("timestamp with time zone");
        mb.Entity<Establishment>().Property(e => e.UpdatedUtc).HasColumnType("timestamp with time zone");
        mb.Entity<Establishment>().Property(e => e.LogoImageBase64).HasColumnType("text");
        mb.Entity<Establishment>().Property(e => e.BannerImageBase64).HasColumnType("text");
        mb.Entity<Establishment>().HasOne(e => e.ManagerRpProfile).WithMany()
            .HasForeignKey(e => e.ManagerRpProfileId).OnDelete(DeleteBehavior.SetNull);
        mb.Entity<Establishment>().HasMany(e => e.Events).WithOne(ev => ev.Establishment)
            .HasForeignKey(ev => ev.EstablishmentId).OnDelete(DeleteBehavior.Cascade);

        mb.Entity<EstablishmentEvent>().ToTable("establishment_events");
        mb.Entity<EstablishmentEvent>().HasIndex(e => e.EstablishmentId);
        mb.Entity<EstablishmentEvent>().Property(e => e.Description).HasColumnType("text");
        mb.Entity<EstablishmentEvent>().Property(e => e.StartsAtUtc).HasColumnType("timestamp with time zone");
        mb.Entity<EstablishmentEvent>().Property(e => e.EndsAtUtc).HasColumnType("timestamp with time zone");
        mb.Entity<EstablishmentEvent>().Property(e => e.CreatedUtc).HasColumnType("timestamp with time zone");

        mb.Entity<EstablishmentAffiliation>().ToTable("establishment_affiliations");
        mb.Entity<EstablishmentAffiliation>().HasIndex(a => new { a.EstablishmentId, a.RpProfileId }).IsUnique();
        mb.Entity<EstablishmentAffiliation>().HasIndex(a => a.RpProfileId);
        mb.Entity<EstablishmentAffiliation>().HasIndex(a => a.UserUID);
        mb.Entity<EstablishmentAffiliation>().Property(a => a.RequestedUtc).HasColumnType("timestamp with time zone");
        mb.Entity<EstablishmentAffiliation>().Property(a => a.RespondedUtc).HasColumnType("timestamp with time zone");
        mb.Entity<EstablishmentAffiliation>().HasOne(a => a.Establishment).WithMany()
            .HasForeignKey(a => a.EstablishmentId).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<EstablishmentAffiliation>().HasOne(a => a.RpProfile).WithMany()
            .HasForeignKey(a => a.RpProfileId).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<EstablishmentAffiliation>().HasOne(a => a.User).WithMany()
            .HasForeignKey(a => a.UserUID).OnDelete(DeleteBehavior.Cascade);
    }

    private static void ConfigureWildRpEntities(ModelBuilder mb)
    {
        mb.Entity<WildRpAnnouncement>().ToTable("wild_rp_announcements");
        mb.Entity<WildRpAnnouncement>().HasIndex(a => a.UserUID).IsUnique();
        mb.Entity<WildRpAnnouncement>().HasIndex(a => a.ExpiresAtUtc);
        mb.Entity<WildRpAnnouncement>().HasIndex(a => a.WorldId);
        mb.Entity<WildRpAnnouncement>().HasOne(a => a.Owner).WithMany().HasForeignKey(a => a.UserUID).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<WildRpAnnouncement>().HasOne(a => a.RpProfile).WithMany()
            .HasForeignKey(a => a.RpProfileId).OnDelete(DeleteBehavior.SetNull);
        mb.Entity<WildRpAnnouncement>().Property(a => a.CreatedAtUtc).HasColumnType("timestamp with time zone");
        mb.Entity<WildRpAnnouncement>().Property(a => a.ExpiresAtUtc).HasColumnType("timestamp with time zone");
    }
}
