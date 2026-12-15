using KYC.API.Composition;
using Mehedi.Application.SharedKernel.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace KYC.API.Tests;

/// <summary><c>Cache:Provider</c> picks the cache server; nothing here opens a connection.</summary>
public class CacheRegistrationTests
{
    private static IConfiguration Config(params (string Key, string Value)[] settings) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(setting => setting.Key, setting => (string?)setting.Value))
            .Build();

    [Fact]
    public void DistCache_is_the_default()
    {
        var config = Config();

        Assert.Equal(CacheProvider.DistCache, CacheRegistration.GetCacheProvider(config));
        Assert.Equal("distcache", CacheRegistration.HealthCheckName(config));
    }

    [Theory]
    [InlineData("Redis", CacheProvider.Redis)]
    [InlineData("redis", CacheProvider.Redis)]
    [InlineData("DistCache", CacheProvider.DistCache)]
    [InlineData("distcache", CacheProvider.DistCache)]
    public void The_provider_can_be_selected(string value, CacheProvider expected)
    {
        var config = Config((CacheRegistration.ProviderKey, value));

        Assert.Equal(expected, CacheRegistration.GetCacheProvider(config));
        Assert.Equal(expected.ToString().ToLowerInvariant(), CacheRegistration.HealthCheckName(config));
    }

    [Fact]
    public void An_unknown_provider_fails_fast_and_names_the_valid_ones()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => CacheRegistration.GetCacheProvider(Config((CacheRegistration.ProviderKey, "Memcached"))));

        Assert.Contains("DistCache", error.Message);
        Assert.Contains("Redis", error.Message);
    }

    [Theory]
    [InlineData("DistCache")]
    [InlineData("Redis")]
    public void Either_provider_registers_the_cache_service(string value)
    {
        var services = new ServiceCollection().AddLogging();

        services.AddCacheInfrastructureServices(Config(
            (CacheRegistration.ProviderKey, value),
            ("ConnectionStrings:CacheConnection", "localhost:1,abortConnect=false")));

        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(ICacheService));
    }
}
