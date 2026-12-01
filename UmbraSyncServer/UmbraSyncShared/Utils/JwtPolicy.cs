namespace MareSynchronosShared.Utils;

public static class JwtPolicy
{
    public const int DefaultLifetimeMinutes = 60;
    private const int MinLifetimeMinutes = 5;
    private const int MaxLifetimeMinutes = 1440;
    private const int FingerprintLength = 16;

    public static TimeSpan Lifetime(int configuredMinutes)
        => TimeSpan.FromMinutes((double)Math.Clamp(configuredMinutes, MinLifetimeMinutes, MaxLifetimeMinutes));

    public static string KeyFingerprint(string hashedKey)
        => StringUtils.Sha256String("umbra-key-fp:" + hashedKey)[..FingerprintLength];
}
