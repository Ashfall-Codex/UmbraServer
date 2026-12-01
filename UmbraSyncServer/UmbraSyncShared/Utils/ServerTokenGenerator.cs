using MareSynchronosShared.Utils.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;

namespace MareSynchronosShared.Utils;

public class ServerTokenGenerator
{
    private static readonly TimeSpan RenewalMargin = TimeSpan.FromMinutes(5);

    private readonly IOptionsMonitor<MareConfigurationBase> _configuration;
    private readonly ILogger<ServerTokenGenerator> _logger;
    private readonly object _tokenLock = new();
    private string _signingKey = string.Empty;
    private string _token = string.Empty;
    private DateTime _renewAtUtc = DateTime.MinValue;

    public ServerTokenGenerator(IOptionsMonitor<MareConfigurationBase> configuration, ILogger<ServerTokenGenerator> logger)
    {
        _configuration = configuration;
        _logger = logger;
    }

    public string Token
    {
        get
        {
            MareConfigurationBase configuration = _configuration.CurrentValue;
            DateTime now = DateTime.UtcNow;
            lock (_tokenLock)
            {
                if (now < _renewAtUtc && string.Equals(_signingKey, configuration.Jwt, StringComparison.Ordinal))
                    return _token;

                return GenerateToken(configuration, now);
            }
        }
    }

    private string GenerateToken(MareConfigurationBase configuration, DateTime now)
    {
        TimeSpan lifetime = JwtPolicy.Lifetime(configuration.JwtLifetimeMinutes);
        TimeSpan half = lifetime / 2;
        TimeSpan margin = half < RenewalMargin ? half : RenewalMargin;
        var authSigningKey = new SymmetricSecurityKey(Encoding.ASCII.GetBytes(configuration.Jwt));

        var descriptor = new SecurityTokenDescriptor()
        {
            Subject = new ClaimsIdentity(new List<Claim>()
            {
                new Claim(MareClaimTypes.Uid, configuration.ShardName),
                new Claim(MareClaimTypes.Internal, "true"),
            }),
            IssuedAt = now,
            NotBefore = now,
            Expires = now + lifetime,
            SigningCredentials = new SigningCredentials(authSigningKey, SecurityAlgorithms.HmacSha256Signature),
        };

        var handler = new JwtSecurityTokenHandler();
        _token = handler.CreateJwtSecurityToken(descriptor).RawData;
        _signingKey = configuration.Jwt;
        _renewAtUtc = now + lifetime - margin;

        _logger.LogInformation("Generated Token");

        return _token;
    }
}
