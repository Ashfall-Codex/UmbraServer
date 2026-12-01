using MareSynchronosShared.Utils;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace MareSynchronosShared.Utils.Configuration;

public class MareConfigurationBase : IMareConfiguration
{
    public int DbContextPoolSize { get; set; } = 100;
    [SensitiveConfiguration]
    public string Jwt { get; set; } = string.Empty;
    public Uri MainServerAddress { get; set; }
    public int RedisPool { get; set; } = 50;
    public int MetricsPort { get; set; }
    [SensitiveConfiguration]
    public string RedisConnectionString { get; set; } = string.Empty;
    public string ShardName { get; set; } = string.Empty;
    public int JwtLifetimeMinutes { get; set; } = 60;
    public bool ValidateJwtLifetime { get; set; } = false;

    public T GetValue<T>(string key)
    {
        var prop = GetType().GetProperty(key);
        if (prop == null) throw new KeyNotFoundException(key);
        if (prop.PropertyType != typeof(T)) throw new ArgumentException($"Requested {key} with T:{typeof(T)}, where {key} is {prop.PropertyType}", nameof(key));
        return (T)prop.GetValue(this);
    }

    public T GetValueOrDefault<T>(string key, T defaultValue)
    {
        var prop = GetType().GetProperty(key);
        if (prop == null) return defaultValue;
        if (prop.PropertyType != typeof(T)) throw new ArgumentException($"Requested {key} with T:{typeof(T)}, where {key} is {prop.PropertyType}", nameof(key));
        return (T)prop.GetValue(this);
    }

    public string SerializeValue(string key, string defaultValue)
    {
        var prop = GetType().GetProperty(key);
        if (prop == null) return defaultValue;
        if (prop.GetCustomAttribute<RemoteConfigurationAttribute>() == null) return defaultValue;
        return JsonSerializer.Serialize(prop.GetValue(this), prop.PropertyType);
    }

    public override string ToString()
    {
        StringBuilder sb = new();
        sb.AppendLine(base.ToString());
        sb.AppendLine($"{nameof(MainServerAddress)} => {MainServerAddress}");
        sb.AppendLine($"{nameof(RedisConnectionString)} => ***");
        sb.AppendLine($"{nameof(ShardName)} => {ShardName}");
        sb.AppendLine($"{nameof(DbContextPoolSize)} => {DbContextPoolSize}");
        sb.AppendLine($"{nameof(JwtLifetimeMinutes)} => {JwtLifetimeMinutes}");
        sb.AppendLine($"{nameof(ValidateJwtLifetime)} => {ValidateJwtLifetime}");
        return sb.ToString();
    }
}
