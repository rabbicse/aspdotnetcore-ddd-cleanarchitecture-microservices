using KYC.Cache.Infrastructure.Services;
using Mehedi.Application.SharedKernel.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace KYC.Cache.Infrastructure;

public static class DependencyInjection
{
    /// <summary>The connection string every cache provider reads: a StackExchange.Redis configuration string.</summary>
    public const string ConnectionStringName = "CacheConnection";

    /// <summary>Prefix of every key KYC writes, so the cache server can be shared.</summary>
    public const string InstanceName = "KYC";

    /// <summary>
    /// Registers the provider-agnostic part of the cache: <see cref="ICacheService"/> and its <see cref="CacheOptions"/>,
    /// plus the StackExchange.Redis <c>IDistributedCache</c> pointed at <c>ConnectionStrings:CacheConnection</c>.
    /// Provider projects call this; the API composes a provider, not this method.
    /// </summary>
    /// <exception cref="InvalidOperationException">The <c>ConnectionStrings:CacheConnection</c> setting is missing.</exception>
    public static IServiceCollection AddCacheCore(this IServiceCollection services, IConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var connectionString = config.GetConnectionString(ConnectionStringName)
            ?? throw new InvalidOperationException(
                $"Connection string 'ConnectionStrings:{ConnectionStringName}' is not configured.");

        services.AddOptions<CacheOptions>()
            // Bind from the configuration passed in, so the method works without IConfiguration in the container.
            .Bind(config.GetSection(CacheOptions.Name), binderOptions => binderOptions.BindNonPublicProperties = true)
            .Validate(
                options => options.AbsoluteExpirationInHours > 0 && options.SlidingExpirationInSeconds > 0,
                $"{CacheOptions.Name}:AbsoluteExpirationInHours and {CacheOptions.Name}:SlidingExpirationInSeconds must both be greater than zero.");

        return services
            .AddScoped<ICacheService, DistributedCacheService>()
            .AddStackExchangeRedisCache(clientOptions =>
            {
                clientOptions.InstanceName = InstanceName;
                clientOptions.Configuration = connectionString;
            });
    }
}
