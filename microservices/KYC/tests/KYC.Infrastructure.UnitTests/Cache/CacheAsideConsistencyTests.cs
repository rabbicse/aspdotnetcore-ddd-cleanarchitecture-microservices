using KYC.Cache.DistCache.Infrastructure;
using KYC.Tests.Shared;
using Mehedi.Application.SharedKernel.Services;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Internal;
using Microsoft.Extensions.Options;

namespace KYC.Infrastructure.UnitTests.Cache;

/// <summary>
/// The real cache-aside service and query handlers over an in-process <see cref="IDistributedCache"/>, so the race is
/// covered without Docker. <c>CacheTests</c> in the integration tests replays it on DistCache and Redis.
/// </summary>
public sealed class CacheAsideConsistencyTests
{
    private readonly ManualClock _clock = new();
    private readonly IDistributedCache _server;

    public CacheAsideConsistencyTests() =>
        _server = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions { Clock = _clock }));

    private ServiceProvider BuildProvider()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:CacheConnection"] = "localhost:1,abortConnect=false",
                ["CacheOptions:ExpirationInSeconds"] = "60"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDistCacheInfrastructureServices(configuration);
        services.AddSingleton(_server); // stands in for the cache server, shared by every "replica"

        return services.BuildServiceProvider();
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
    public async Task An_entry_expires_even_while_a_client_keeps_reading_it()
    {
        await using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var cache = scope.ServiceProvider.GetRequiredService<ICacheService>();
        var factoryCalls = 0;
        Task<string> Factory() => Task.FromResult($"value {++factoryCalls}");

        await cache.GetOrCreateAsync("key", Factory);
        _clock.Advance(TimeSpan.FromSeconds(40));
        await cache.GetOrCreateAsync("key", Factory);
        _clock.Advance(TimeSpan.FromSeconds(40));

        Assert.Equal("value 2", await cache.GetOrCreateAsync("key", Factory));
    }

    private sealed class ManualClock : ISystemClock
    {
        public DateTimeOffset UtcNow { get; private set; } = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

        public void Advance(TimeSpan by) => UtcNow += by;
    }
}
