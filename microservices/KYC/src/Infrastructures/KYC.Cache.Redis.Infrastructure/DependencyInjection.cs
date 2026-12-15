using KYC.Cache.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace KYC.Cache.Redis.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// Registers the cache on Redis. <c>ConnectionStrings:CacheConnection</c> is a StackExchange.Redis configuration
    /// string such as <c>redis:6379,abortConnect=false</c>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The <c>ConnectionStrings:CacheConnection</c> setting is missing.</exception>
    public static IServiceCollection AddRedisCacheInfrastructureServices(this IServiceCollection services, IConfiguration config) =>
        services.AddCacheCore(config);
}
