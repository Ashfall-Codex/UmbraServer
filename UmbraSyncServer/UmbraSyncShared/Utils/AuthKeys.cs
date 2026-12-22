#nullable enable

namespace MareSynchronosShared.Utils;

public static class AuthKeys
{
    private const string StoredPrefix = "umbra-auth-v2:";

    public static string StoredHash(string clientHash) => StringUtils.Sha256String(StoredPrefix + clientHash);

    public static string StoredHashFromSecret(string secretKey) => StoredHash(StringUtils.Sha256String(secretKey));

    public static string FingerprintFromSecret(string secretKey) => JwtPolicy.KeyFingerprint(StringUtils.Sha256String(secretKey));
}
