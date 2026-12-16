using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using KYC.Cache.DistCache.Infrastructure;
using KYC.Cache.Redis.Infrastructure;

namespace KYC.Hosting;

/// <summary>The cache servers KYC can use. Both speak the Redis protocol.</summary>
public enum CacheProvider
{
    /// <summary>DistCache (https://github.com/rabbicse/distcache), the default.</summary>
    DistCache,

    /// <summary>Redis.</summary>
    Redis,
}

/// <summary>Chooses the cache server from the <c>Cache:Provider</c> setting.</summary>
public static class CacheRegistration
{
    public const string ProviderKey = "Cache:Provider";

    /// <summary>
    /// Registers the cache on DistCache (<c>Cache:Provider=DistCache</c>, the default) or Redis
    /// (<c>Cache:Provider=Redis</c>). Either way the server is reached through <c>ConnectionStrings:CacheConnection</c>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The provider is unknown, or the connection string is missing.</exception>
    public static IServiceCollection AddCacheInfrastructureServices(this IServiceCollection services, IConfiguration config) =>
        GetCacheProvider(config) switch
        {
            CacheProvider.Redis => services.AddRedisCacheInfrastructureServices(config),
            _ => services.AddDistCacheInfrastructureServices(config),
        };

    /// <summary>Reads <c>Cache:Provider</c>; <see cref="CacheProvider.DistCache"/> when it is not set.</summary>
    public static CacheProvider GetCacheProvider(IConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var value = config[ProviderKey];
        if (string.IsNullOrWhiteSpace(value))
        {
            return CacheProvider.DistCache;
        }

        return Enum.TryParse<CacheProvider>(value, ignoreCase: true, out var provider) && Enum.IsDefined(provider)
            ? provider
            : throw new InvalidOperationException(
                $"'{ProviderKey}' is '{value}'; use one of: {string.Join(", ", Enum.GetNames<CacheProvider>())}.");
    }

    /// <summary>The readiness check's name: the cache server in use (<c>distcache</c> or <c>redis</c>).</summary>
    public static string HealthCheckName(IConfiguration config) => GetCacheProvider(config).ToString().ToLowerInvariant();
}
