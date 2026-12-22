using MareSynchronosAuthService.Authentication;
using MareSynchronosShared.Data;
using MareSynchronosShared.Metrics;
using MareSynchronosShared.Models;
using MareSynchronosShared.Services;
using MareSynchronosShared.Utils;
using MareSynchronosShared.Utils.Configuration;
using Microsoft.EntityFrameworkCore;

namespace MareSynchronosAuthService.Services;

public class SecretKeyAuthenticatorService
{
    private readonly MareMetrics _metrics;
    private readonly MareDbContext _mareDbContext;
    private readonly IConfigurationService<AuthServiceConfiguration> _configurationService;
    private readonly ILogger<SecretKeyAuthenticatorService> _logger;
    private static readonly IpAttemptLimiter FailedAuthorizations = new();

    public SecretKeyAuthenticatorService(MareMetrics metrics, MareDbContext mareDbContext,
        IConfigurationService<AuthServiceConfiguration> configuration, ILogger<SecretKeyAuthenticatorService> logger)
    {
        _logger = logger;
        _configurationService = configuration;
        _metrics = metrics;
        _mareDbContext = mareDbContext;
    }

    public async Task<SecretKeyAuthReply> AuthorizeAsync(string ip, string hashedSecretKey)
    {
        _metrics.IncCounter(MetricsAPI.CounterAuthenticationRequests);

        string storedHash = AuthKeys.StoredHash(hashedSecretKey);
        var authReply = await FindAuthAsync(storedHash).ConfigureAwait(false);
        if (authReply == null && await UpgradeLegacyKeyAsync(hashedSecretKey, storedHash).ConfigureAwait(false))
        {
            authReply = await FindAuthAsync(storedHash).ConfigureAwait(false);
        }

        if (authReply == null)
        {
            if (FailedAuthorizations.Count(ip) > GetFailedAuthLimit())
            {
                return new(Success: false, Uid: null, TempBan: true, Alias: null, Permaban: false);
            }

            return AuthenticationFailure(ip);
        }

        bool banned = authReply.IsBanned;
        if (!banned)
        {
            string root = authReply.PrimaryUserUID ?? authReply.UserUID;
            banned = await _mareDbContext.Auth.AsNoTracking()
                .AnyAsync(a => a.IsBanned && (a.UserUID == root || a.PrimaryUserUID == root)).ConfigureAwait(false);
        }

        _metrics.IncCounter(MetricsAPI.CounterAuthenticationSuccesses);

        return new(true, authReply.UserUID, authReply.User?.Alias ?? string.Empty, TempBan: false, banned);
    }

    private Task<Auth> FindAuthAsync(string storedHash)
        => _mareDbContext.Auth.Include(a => a.User).AsNoTracking().SingleOrDefaultAsync(u => u.HashedKey == storedHash);

    private async Task<bool> UpgradeLegacyKeyAsync(string clientHash, string storedHash)
    {
        string fingerprint = JwtPolicy.KeyFingerprint(clientHash);
        int updated = await _mareDbContext.Auth
            .Where(a => a.HashedKey == clientHash && a.KeyFingerprint == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.HashedKey, storedHash)
                .SetProperty(a => a.KeyFingerprint, fingerprint)).ConfigureAwait(false);
        if (updated > 0) _logger.LogInformation("Clé d'authentification convertie au nouveau format de stockage");
        return updated > 0;
    }

    private int GetFailedAuthLimit()
        => Math.Max(0, _configurationService.GetValueOrDefault(nameof(AuthServiceConfiguration.FailedAuthForTempBan), 5));

    private SecretKeyAuthReply AuthenticationFailure(string ip)
    {
        _metrics.IncCounter(MetricsAPI.CounterAuthenticationFailures);

        _logger.LogWarning("Failed authorization from {ip}", ip);
        var whitelisted = _configurationService.GetValueOrDefault<ICollection<string>>(nameof(AuthServiceConfiguration.WhitelistedIps), Array.Empty<string>());
        if (!whitelisted.Any(w => ip.Contains(w, StringComparison.OrdinalIgnoreCase)))
        {
            int limit = GetFailedAuthLimit();
            var duration = TimeSpan.FromMinutes(_configurationService.GetValueOrDefault(nameof(AuthServiceConfiguration.TempBanDurationInMinutes), 5));
            if (FailedAuthorizations.Increment(ip, duration) == limit + 1)
            {
                _logger.LogWarning("TempBan {ip} for authorization spam", ip);
                FailedAuthorizations.Extend(ip, duration);
            }
        }

        return new(Success: false, Uid: null, Alias: null, TempBan: false, Permaban: false);
    }
}
