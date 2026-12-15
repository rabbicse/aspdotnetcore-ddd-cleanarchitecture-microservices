using KYC.Cache.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace KYC.Cache.DistCache.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// Registers the cache on DistCache (https://github.com/rabbicse/distcache), KYC's default cache server.
    /// DistCache speaks the Redis protocol, so the StackExchange.Redis client is used unchanged;
    /// <c>ConnectionStrings:CacheConnection</c> is a configuration string such as
    /// <c>distcache:6379,password=...,abortConnect=false</c>. DistCache refuses remote clients without a password
    /// (protected mode), so the connection string normally carries one.
    /// </summary>
    /// <exception cref="InvalidOperationException">The <c>ConnectionStrings:CacheConnection</c> setting is missing.</exception>
    public static IServiceCollection AddDistCacheInfrastructureServices(this IServiceCollection services, IConfiguration config) =>
        services.AddCacheCore(config);
}
