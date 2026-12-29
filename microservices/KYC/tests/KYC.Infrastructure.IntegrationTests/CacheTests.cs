using KYC.Application.UseCases.Customers.DTOs;
using KYC.Tests.Shared;
using KYC.Infrastructure.IntegrationTests.Fixtures;
using KYC.Cache.DistCache.Infrastructure;
using KYC.Cache.Redis.Infrastructure;
using Mehedi.Application.SharedKernel.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace KYC.Infrastructure.IntegrationTests;

/// <summary>
/// The cache-aside behaviour, run once per cache server: DistCache (the default) and Redis. Both speak the Redis protocol,
/// so the same tests prove the same client works against each.
/// </summary>
public abstract class CacheTests
{
    protected abstract string ConnectionString { get; }

    protected abstract void AddCache(IServiceCollection services, IConfiguration configuration);

    private ServiceProvider BuildProvider() => BuildProvider(expirationInSeconds: 60);

    private ServiceProvider BuildProvider(int expirationInSeconds)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:CacheConnection"] = ConnectionString,
                ["CacheOptions:ExpirationInSeconds"] = expirationInSeconds.ToString()
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        AddCache(services, configuration);

        return services.BuildServiceProvider();
    }

    private static string UniqueKey() => $"test:{Guid.NewGuid():N}";

    [Fact]
    public async Task The_factory_runs_once_and_later_calls_are_served_from_the_cache()
    {
        using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var cache = scope.ServiceProvider.GetRequiredService<ICacheService>();
        var key = UniqueKey();
        var factoryCalls = 0;

        Task<string> Factory()
        {
            factoryCalls++;
            return Task.FromResult("value");
        }

        var first = await cache.GetOrCreateAsync(key, Factory);
        var second = await cache.GetOrCreateAsync(key, Factory);

        Assert.Equal("value", first);
        Assert.Equal("value", second);
        Assert.Equal(1, factoryCalls);
    }

    [Fact]
    public async Task Removing_a_key_makes_the_next_call_run_the_factory_again()
    {
        using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var cache = scope.ServiceProvider.GetRequiredService<ICacheService>();
        var key = UniqueKey();
        var factoryCalls = 0;

        Task<string> Factory()
        {
            factoryCalls++;
            return Task.FromResult($"value {factoryCalls}");
        }

        await cache.GetOrCreateAsync(key, Factory);
        await cache.RemoveAsync(key);
        var afterRemoval = await cache.GetOrCreateAsync(key, Factory);

        Assert.Equal(2, factoryCalls);
        Assert.Equal("value 2", afterRemoval);
    }

    [Fact]
    public async Task A_null_result_is_not_cached()
    {
        using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var cache = scope.ServiceProvider.GetRequiredService<ICacheService>();
        var key = UniqueKey();
        var factoryCalls = 0;

        Task<string?> Factory()
        {
            factoryCalls++;
            return Task.FromResult<string?>(null);
        }

        await cache.GetOrCreateAsync(key, Factory);
        await cache.GetOrCreateAsync(key, Factory);

        Assert.Equal(2, factoryCalls);
    }

    [Fact]
    public async Task A_read_that_was_in_flight_during_an_invalidation_does_not_leave_the_old_customer_cached()
    {
        await using var race = new CustomerCacheRace(BuildProvider);
        race.Seed();

        race.Store.HoldNextRead();
        var inFlight = race.ReadCustomerAsync(replica: 0);
        await race.Store.ReadIsHeld;
        await race.ProjectVerificationAsync();
        race.Store.ReleaseRead();

        Assert.Equal("Pending", await inFlight); // it loaded before the write: a legitimate answer
        Assert.Equal("Verified", await race.ReadCustomerAsync(replica: 1));
        Assert.Equal("Verified", await race.ReadCustomerAsync(replica: 0));
    }

    [Fact]
    public async Task A_list_read_that_was_in_flight_during_an_invalidation_does_not_leave_the_old_page_cached()
    {
        await using var race = new CustomerCacheRace(BuildProvider);
        race.Seed();

        race.Store.HoldNextRead();
        var inFlight = race.ReadListAsync(replica: 0);
        await race.Store.ReadIsHeld;
        await race.ProjectVerificationAsync();
        race.Store.ReleaseRead();

        Assert.Equal("Pending", await inFlight);
        Assert.Equal("Verified", await race.ReadListAsync(replica: 1));
    }

    [Fact]
    public async Task Reading_an_entry_does_not_extend_its_life()
    {
        using var provider = BuildProvider(expirationInSeconds: 2);
        await using var scope = provider.CreateAsyncScope();
        var cache = scope.ServiceProvider.GetRequiredService<ICacheService>();
        var key = UniqueKey();
        var factoryCalls = 0;

        Task<string> Factory() => Task.FromResult($"value {++factoryCalls}");

        // A client polling more often than the entry lives.
        for (var poll = 0; poll < 8; poll++)
        {
            await cache.GetOrCreateAsync(key, Factory);
            await Task.Delay(TimeSpan.FromMilliseconds(500));
        }

        Assert.True(factoryCalls >= 2, "The entry outlived its expiry because it was being read.");
    }

    [Fact]
    public async Task A_customer_list_survives_the_round_trip_through_the_cache_server()
    {
        using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var cache = scope.ServiceProvider.GetRequiredService<ICacheService>();
        var key = UniqueKey();
        var id = Guid.NewGuid();
        IReadOnlyList<CustomerQueryModel> original = [new CustomerQueryModel(id, "Ada", "Lovelace", new DateTime(1990, 5, 17))];

        await cache.GetOrCreateAsync<CustomerQueryModel>(key, () => Task.FromResult(original));
        Func<Task<IReadOnlyList<CustomerQueryModel>>> mustNotRun =
            () => throw new InvalidOperationException("The value should have come from the cache.");
        var cached = await cache.GetOrCreateAsync<CustomerQueryModel>(key, mustNotRun);

        var customer = Assert.Single(cached);
        Assert.Equal(id, customer.Id);
        Assert.Equal("Ada", customer.FirstName);
        Assert.Equal("Lovelace", customer.LastName);
        Assert.Equal(new DateTime(1990, 5, 17), customer.Dob);
    }
}

[Trait("Category", "Integration")]
public sealed class DistCacheTests(DistCacheFixture distCache) : CacheTests, IClassFixture<DistCacheFixture>
{
    protected override string ConnectionString => distCache.ConnectionString;

    protected override void AddCache(IServiceCollection services, IConfiguration configuration) =>
        services.AddDistCacheInfrastructureServices(configuration);
}

[Trait("Category", "Integration")]
public sealed class RedisCacheTests(RedisFixture redis) : CacheTests, IClassFixture<RedisFixture>
{
    protected override string ConnectionString => redis.ConnectionString;

    protected override void AddCache(IServiceCollection services, IConfiguration configuration) =>
        services.AddRedisCacheInfrastructureServices(configuration);
}
