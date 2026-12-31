using UmbraSync.API.Data;
using UmbraSync.API.Data.Enum;
using UmbraSync.API.Dto;
using UmbraSync.API.SignalR;
using MareSynchronosServer.Services;
using MareSynchronosServer.Services.AutoDetect;
using MareSynchronosServer.Utils;
using MareSynchronosShared;
using MareSynchronosShared.Data;
using MareSynchronosShared.Metrics;
using MareSynchronosShared.Services;
using MareSynchronosShared.Utils.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis.Extensions.Core.Abstractions;
using System.Collections.Concurrent;

namespace MareSynchronosServer.Hubs;

[Authorize(Policy = "Authenticated")]
public partial class MareHub : Hub<IMareHub>, IMareHub
{
    private readonly MareMetrics _mareMetrics;
    private readonly SystemInfoService _systemInfoService;
    private readonly IHttpContextAccessor _contextAccessor;
    private readonly MareHubLogger _logger;
    private readonly string _shardName;
    private readonly int _maxExistingGroupsByUser;
    private readonly int _maxJoinedGroupsByUser;
    private readonly int _maxGroupUserCount;
    private readonly int _defaultGroupUserCount;
    private readonly int _absoluteMaxGroupUserCount;
    private readonly IRedisDatabase _redis;
    private readonly GPoseLobbyDistributionService _gPoseLobbyDistributionService;
    private readonly OnlineSyncedPairCacheService _pairCacheService;
    private readonly GroupAdminService _groupAdmin;
    private readonly ProfileService _profiles;
    private readonly Uri _fileServerAddress;
    private readonly Version _expectedClientVersion;
    private readonly int _maxCharaDataByUser;
    private readonly int _maxStageSharesByUser;
    private readonly int _maxHousingScenariosByUser;
    private readonly int _maxSharedHomesByUser;
    private readonly AutoDetectScheduleCache _autoDetectScheduleCache;
    private readonly McdfShareStorage _mcdfStorage;

    private readonly Lazy<MareDbContext> _dbContextLazy;
    private MareDbContext DbContext => _dbContextLazy.Value;
    private readonly IDbContextFactory<MareDbContext> _dbContextFactory;

    private static readonly ConcurrentDictionary<string, ConnectionMeta> ConnectionMetaByConnectionId = new(StringComparer.Ordinal);
    private readonly record struct ConnectionMeta(DateTime ConnectedAtUtc, string Transport, string Continent);
    private static readonly ConcurrentDictionary<string, string> _userConnections = new(StringComparer.Ordinal);
    public static IReadOnlyCollection<KeyValuePair<string, string>> GetActiveUserConnections()
        => _userConnections.ToArray();

    public MareHub(MareMetrics mareMetrics,
        IDbContextFactory<MareDbContext> mareDbContextFactory, ILogger<MareHub> logger, SystemInfoService systemInfoService,
        IConfigurationService<ServerConfiguration> configuration, IHttpContextAccessor contextAccessor,
        IRedisDatabase redisDb, GPoseLobbyDistributionService gPoseLobbyDistributionService,
        AutoDetectScheduleCache autoDetectScheduleCache, OnlineSyncedPairCacheService pairCacheService,
        McdfShareStorage mcdfStorage, GroupAdminService groupAdmin, ProfileService profiles)
    {
        _groupAdmin = groupAdmin;
        _profiles = profiles;
        _mareMetrics = mareMetrics;
        _mcdfStorage = mcdfStorage;
        _systemInfoService = systemInfoService;
        _shardName = configuration.GetValue<string>(nameof(ServerConfiguration.ShardName));
        _maxExistingGroupsByUser = configuration.GetValueOrDefault(nameof(ServerConfiguration.MaxExistingGroupsByUser), 3);
        _maxJoinedGroupsByUser = configuration.GetValueOrDefault(nameof(ServerConfiguration.MaxJoinedGroupsByUser), 6);
        _maxGroupUserCount = configuration.GetValueOrDefault(nameof(ServerConfiguration.MaxGroupUserCount), 200);
        _defaultGroupUserCount = configuration.GetValueOrDefault(nameof(ServerConfiguration.DefaultGroupUserCount), 100);
        _absoluteMaxGroupUserCount = configuration.GetValueOrDefault(nameof(ServerConfiguration.AbsoluteMaxGroupUserCount), 200);
        _fileServerAddress = configuration.GetValue<Uri>(nameof(ServerConfiguration.CdnFullUrl));
        _expectedClientVersion = configuration.GetValueOrDefault(nameof(ServerConfiguration.ExpectedClientVersion), new Version(0, 0, 0));
        _maxCharaDataByUser = configuration.GetValueOrDefault(nameof(ServerConfiguration.MaxCharaDataByUser), 30);
        _maxStageSharesByUser = configuration.GetValueOrDefault(nameof(ServerConfiguration.MaxStageSharesByUser), 100);
        _maxHousingScenariosByUser = configuration.GetValueOrDefault(nameof(ServerConfiguration.MaxHousingScenariosByUser), 100);
        _maxSharedHomesByUser = configuration.GetValueOrDefault(nameof(ServerConfiguration.MaxSharedHomesByUser), 30);
        _contextAccessor = contextAccessor;
        _redis = redisDb;
        _gPoseLobbyDistributionService = gPoseLobbyDistributionService;
        _pairCacheService = pairCacheService;
        _autoDetectScheduleCache = autoDetectScheduleCache;
        _logger = new MareHubLogger(this, logger);
        _dbContextFactory = mareDbContextFactory;
        _dbContextLazy = new Lazy<MareDbContext>(() => mareDbContextFactory.CreateDbContext());
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DbContext.Dispose();
        }

        base.Dispose(disposing);
    }

    [Authorize(Policy = "Identified")]
    public async Task<ConnectionDto> GetConnectionDto()
    {
        _logger.LogCallInfo();

        _mareMetrics.IncCounter(MetricsAPI.CounterInitializedConnections);

        await Clients.Caller.Client_UpdateSystemInfo(_systemInfoService.SystemInfoDto).ConfigureAwait(false);

        var dbUser = DbContext.Users.SingleOrDefault(f => f.UID == UserUID);
        dbUser.LastLoggedIn = DateTime.UtcNow;
        await DbContext.SaveChangesAsync().ConfigureAwait(false);

        await Clients.Caller.Client_ReceiveServerMessage(MessageSeverity.Information, "Bienvenue sur UmbraSync ! Utilisateurs en ligne : " + _systemInfoService.SystemInfoDto.OnlineUsers).ConfigureAwait(false);

        return new ConnectionDto(new UserData(dbUser.UID, string.IsNullOrWhiteSpace(dbUser.Alias) ? null : dbUser.Alias))
        {
            CurrentClientVersion = _expectedClientVersion,
            ServerVersion = IMareHub.ApiVersion,
            IsAdmin = dbUser.IsAdmin,
            IsModerator = dbUser.IsModerator,
            ServerInfo = new ServerInfo()
            {
                MaxGroupsCreatedByUser = _maxExistingGroupsByUser,
                ShardName = _shardName,
                MaxGroupsJoinedByUser = _maxJoinedGroupsByUser,
                // Expose absolute max to the client (UI can cap sliders, etc.)
                MaxGroupUserCount = _absoluteMaxGroupUserCount,
                FileServerAddress = _fileServerAddress,
                MaxCharaData = _maxCharaDataByUser
            },
        };
    }

    [Authorize(Policy = "Authenticated")]
    public async Task<bool> CheckClientHealth()
    {
        try
        {
            var exists = await _redis.ExistsAsync("UID:" + UserUID).ConfigureAwait(false);
            if (!exists)
            {
                // Présence expirée alors que la connexion est restée ouverte (jeu figé plus de 60 s) : seule la
                // connexion courante du joueur la recrée. Une ancienne connexion (changement de perso, double
                // instance) réécrirait l'ancien ident : elle reçoit false et le client se reconnecte.
                if (!_userConnections.TryGetValue(UserUID, out var currentConnectionId)
                    || !string.Equals(currentConnectionId, Context.ConnectionId, StringComparison.Ordinal))
                {
                    _logger.LogCallWarning(MareHubLogger.Args("Unhealthy_NotCurrentConnection", Context.ConnectionId, "Current", currentConnectionId ?? "none"));
                    return false;
                }

                _logger.LogCallInfo(MareHubLogger.Args("PresenceRestored", Context.ConnectionId));
            }

            await UpdateUserOnRedis().ConfigureAwait(false);
            await _redis.AddAsync($"active:{UserCharaIdent}", Context.ConnectionId, expiresIn: TimeSpan.FromMinutes(5)).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "CheckClientHealth|Unhealthy_Exception|{type}", ex.GetType().Name);
            return false;
        }
    }

    [Authorize(Policy = "Authenticated")]
    public override async Task OnConnectedAsync()
    {
        if (await RejectInvalidSessionOnConnectAsync().ConfigureAwait(false))
        {
            return;
        }

        var transport = GetTransportType();
        var continent = Continent;
        ConnectionMetaByConnectionId[Context.ConnectionId] = new ConnectionMeta(DateTime.UtcNow, transport, continent);
        string? previousConnectionId = null;
        bool isNewUserConnection = true;
        _userConnections.AddOrUpdate(
            UserUID,
            addValueFactory: _ => Context.ConnectionId,
            updateValueFactory: (_, existing) =>
            {
                previousConnectionId = existing;
                isNewUserConnection = false;
                return Context.ConnectionId;
            });

        if (isNewUserConnection)
        {
            _mareMetrics.IncGaugeWithLabels(MetricsAPI.GaugeConnections, labels: new[] { continent, transport });
        }
        else
        {
            _logger.LogCallWarning(MareHubLogger.Args("UpdatingConnectionId", "Old", previousConnectionId, "New", Context.ConnectionId));
        }

        var connectionPath = IsFallbackConnection() ? "fallback" : "primary";
        _logger.LogCallInfo(MareHubLogger.Args(_contextAccessor.GetIpAddress(), Context.ConnectionId, UserCharaIdent, "Transport", transport, "Path", connectionPath, "UA", GetUserAgent()));

        // Anti-fantôme : détection d'un changement de personnage. À ce stade UID:{uid} contient encore
        // l'ANCIEN ident (UpdateUserOnRedis le réécrit juste après).
        string? previousIdent = await GetUserIdent(UserUID).ConfigureAwait(false);
        bool characterSwitched = !string.IsNullOrEmpty(previousIdent)
            && !string.Equals(previousIdent, UserCharaIdent, StringComparison.Ordinal);

        await SafeLifecycleStep("InitPlayer", () => _pairCacheService.InitPlayer(UserUID)).ConfigureAwait(false);
        await SafeLifecycleStep("UpdateUserOnRedis", () => UpdateUserOnRedis()).ConfigureAwait(false);

        if (characterSwitched)
        {
            // L'utilisateur s'est reconnecté sur un AUTRE perso. Sans ça, l'ancien perso resterait
            // « en ligne » pour les paires jusqu'au timeout de l'ancienne connexion (jusqu'à 30 min).
            // On purge proactivement l'ancien ident et on notifie offline ; le SendOnline ci-dessous
            // ré-établit la présence sur le nouveau perso (les paires re-appliquent la nouvelle apparence).
            await SafeLifecycleStep("CleanupPreviousIdent", async () =>
            {
                await _redis.RemoveAsync($"connections:{previousIdent}", StackExchange.Redis.CommandFlags.FireAndForget).ConfigureAwait(false);
                await _redis.RemoveAsync($"active:{previousIdent}", StackExchange.Redis.CommandFlags.FireAndForget).ConfigureAwait(false);
                _ = await SendOfflineToAllPairedUsers().ConfigureAwait(false);
            }).ConfigureAwait(false);
        }

        bool isFirstConnection = false;
        await SafeLifecycleStep("RegisterConnectionInRedis", async () =>
        {
            await _redis.SetAddAsync($"connections:{UserCharaIdent}", Context.ConnectionId).ConfigureAwait(false);
            await _redis.AddAsync($"active:{UserCharaIdent}", Context.ConnectionId, expiresIn: TimeSpan.FromMinutes(5)).ConfigureAwait(false);
            var connections = await GetLiveConnectionsAsync(UserCharaIdent).ConfigureAwait(false);
            isFirstConnection = connections.Length == 1;
        }).ConfigureAwait(false);

        // Note: pas de push Client_UserSendOnline ici. Le client appelle UserGetOnlinePairs
        // immédiatement après OnConnectedAsync (connexion et reconnexion) : c'est lui qui annonce
        // l'utilisateur en ligne à ses paires. Un second envoi ici faisait réappliquer chaque paire deux fois.
        // Le client peuple ses paires via MarkPairOnline(sendNotif:false).
        // L'ancienne boucle séquentielle (1 RPC par paire) bloquait OnConnectedAsync ~35ms × N paires,
        // ce qui dépassait les ~5s pour les users à >140 paires (ex. 175 paires = 6s) et causait
        // des déconnexions WS systématiques.

        _logger.LogCallInfo(MareHubLogger.Args("Connect setup complete", Context.ConnectionId, isFirstConnection ? "first" : "additional"));

        await base.OnConnectedAsync().ConfigureAwait(false);
    }

    [Authorize(Policy = "Authenticated")]
    public override async Task OnDisconnectedAsync(Exception exception)
    {
        if (IsRejectedSession)
        {
            await base.OnDisconnectedAsync(exception).ConfigureAwait(false);
            return;
        }

        ConnectionMetaByConnectionId.TryRemove(Context.ConnectionId, out var meta);
        var transport = meta.Transport ?? "unknown";
        var continent = meta.Continent ?? Continent;
        var sessionDurationSec = meta.ConnectedAtUtc == default ? -1 : (int)(DateTime.UtcNow - meta.ConnectedAtUtc).TotalSeconds;
        bool isCurrentUserConnection = _userConnections.TryGetValue(UserUID, out var currentConnectionId)
            && string.Equals(currentConnectionId, Context.ConnectionId, StringComparison.Ordinal);
        if (isCurrentUserConnection)
        {
            _userConnections.TryRemove(new KeyValuePair<string, string>(UserUID, Context.ConnectionId));
            _mareMetrics.DecGaugeWithLabels(MetricsAPI.GaugeConnections, labels: new[] { continent, transport });
        }

        var exceptionType = exception?.GetType().Name ?? "null";
        var exceptionMessage = exception?.Message ?? "null";

        var connectionPath = IsFallbackConnection() ? "fallback" : "primary";
        _logger.LogCallInfo(MareHubLogger.Args(
            _contextAccessor.GetIpAddress(),
            Context.ConnectionId,
            UserCharaIdent,
            "Transport", transport,
            "Path", connectionPath,
            "SessionSec", sessionDurationSec,
            "ExceptionType", exceptionType,
            "ExceptionMessage", exceptionMessage));
        
        bool shouldCleanup = false;
        await SafeLifecycleStep("RemoveConnectionFromRedis", async () =>
        {
            await _redis.SetRemoveAsync($"connections:{UserCharaIdent}", Context.ConnectionId).ConfigureAwait(false);
            var connections = await GetLiveConnectionsAsync(UserCharaIdent).ConfigureAwait(false);
            if (connections.Length == 0 && !isCurrentUserConnection)
            {
                // Une nouvelle connexion du joueur a déjà pris la relève (reconnexion rapide) : pas d'offline
                _logger.LogCallInfo(MareHubLogger.Args("SkipOffline_Replaced", Context.ConnectionId));
            }
            else if (connections.Length == 0)
            {
                // Anti-fantôme (garde-fou) : si le UID est désormais en ligne sous un AUTRE ident
                // (changement de perso), NE PAS envoyer offline — l'utilisateur est toujours connecté
                // (sur le nouveau perso). Empêche un offline tardif de l'ancienne connexion qui
                // masquerait le perso courant. UID:{uid} est maintenu vivant par la connexion active.
                var currentIdent = await GetUserIdent(UserUID).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(currentIdent) && !string.Equals(currentIdent, UserCharaIdent, StringComparison.Ordinal))
                {
                    _logger.LogCallInfo(MareHubLogger.Args("SkipOffline_CharacterSwitched", Context.ConnectionId, "Old", UserCharaIdent, "Current", currentIdent));
                }
                else
                {
                    var activeConnectionId = await _redis.GetAsync<string>($"active:{UserCharaIdent}").ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(activeConnectionId) && !string.Equals(activeConnectionId, Context.ConnectionId, StringComparison.Ordinal))
                    {
                        _logger.LogCallWarning(MareHubLogger.Args("ObsoleteConnectionId", Context.ConnectionId, "Active", activeConnectionId));
                    }
                    shouldCleanup = true;
                }
            }
        }).ConfigureAwait(false);

        // Revérifié après les awaits : une reconnexion a pu s'inscrire entre-temps
        if (shouldCleanup && _userConnections.ContainsKey(UserUID))
        {
            _logger.LogCallInfo(MareHubLogger.Args("SkipOffline_Reconnected", Context.ConnectionId));
            shouldCleanup = false;
        }

        if (shouldCleanup)
        {
            await SafeLifecycleStep("GposeLobbyLeave", async () => { _ = await GposeLobbyLeave().ConfigureAwait(false); }).ConfigureAwait(false);
            await SafeLifecycleStep("StageEditLeave", LeaveCurrentStageEditAsync).ConfigureAwait(false);
            await SafeLifecycleStep("QuestSessionLeave", async () => { _ = await QuestSessionLeave().ConfigureAwait(false); }).ConfigureAwait(false);
            await SafeLifecycleStep("WildRpWithdraw", async () => { _ = await WildRpWithdraw().ConfigureAwait(false); }).ConfigureAwait(false);
            if (_userConnections.ContainsKey(UserUID))
            {
                _logger.LogCallInfo(MareHubLogger.Args("SkipOffline_Reconnected", Context.ConnectionId));
            }
            else
            {
                await SafeLifecycleStep("RemoveUserFromRedis", () => RemoveUserFromRedis()).ConfigureAwait(false);
                await SafeLifecycleStep("SendOfflineToAllPairedUsers", async () => { _ = await SendOfflineToAllPairedUsers().ConfigureAwait(false); }).ConfigureAwait(false);
            }
        }

        // Symétrique de InitPlayer (une référence par connexion) : le cache n'est libéré qu'à la dernière connexion.
        await SafeLifecycleStep("DisposePlayer", () => _pairCacheService.DisposePlayer(UserUID)).ConfigureAwait(false);

        SafeLifecycleStep("RemoveTypingGroups", () => { TypingGroupsByConnection.TryRemove(Context.ConnectionId, out _); });

        _logger.LogCallInfo(MareHubLogger.Args("Disconnect cleanup complete", Context.ConnectionId));

        await base.OnDisconnectedAsync(exception).ConfigureAwait(false);
    }

    // Un redémarrage ou un crash du hub laisse dans connections:{ident} les identifiants de connexions mortes :
    // l'utilisateur n'est alors plus jamais « première connexion » et ses paires ne le voient jamais passer hors ligne.
    // Suppose une seule instance du hub : une connexion vivante est forcément connue de ce processus.
    private async Task<string[]> GetLiveConnectionsAsync(string ident)
    {
        var key = $"connections:{ident}";
        var members = await _redis.SetMembersAsync<string>(key).ConfigureAwait(false) ?? [];
        var live = new List<string>(members.Length);
        foreach (var connectionId in members)
        {
            if (ConnectionMetaByConnectionId.ContainsKey(connectionId))
                live.Add(connectionId);
            else
                await _redis.SetRemoveAsync(key, connectionId).ConfigureAwait(false);
        }

        if (live.Count != members.Length)
            _logger.LogCallInfo(MareHubLogger.Args("PrunedStaleConnections", members.Length - live.Count));

        return [.. live];
    }
}
