using System.Net;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Gateway.API.RateLimiting;
using Microsoft.Extensions.DependencyInjection;

namespace Gateway.API.Tests;

/// <summary>Two gateway replicas in front of the same services, sharing one Valkey: the per-client budget is shared.</summary>
[Trait("Category", "Integration")]
public class SharedRateLimitTests(SharedRateLimitTests.Fixture fixture) : IClassFixture<SharedRateLimitTests.Fixture>
{
    [Fact]
    public async Task Two_gateway_replicas_share_one_budget()
    {
        using var first = fixture.First.CreateClient();
        using var second = fixture.Second.CreateClient();

        using var a1 = await first.GetAsync(new Uri("/wallet/api/wallets/me", UriKind.Relative));
        using var b1 = await second.GetAsync(new Uri("/wallet/api/wallets/me", UriKind.Relative));
        using var a2 = await first.GetAsync(new Uri("/wallet/api/wallets/me", UriKind.Relative));
        using var b2 = await second.GetAsync(new Uri("/wallet/api/wallets/me", UriKind.Relative));
        using var a3 = await first.GetAsync(new Uri("/wallet/api/wallets/me", UriKind.Relative));

        // A budget of 3 for this client across both replicas (each alone would allow 3).
        Assert.Equal(HttpStatusCode.OK, a1.StatusCode);
        Assert.Equal(HttpStatusCode.OK, b1.StatusCode);
        Assert.Equal(HttpStatusCode.OK, a2.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, b2.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, a3.StatusCode);
        Assert.NotNull(b2.Headers.RetryAfter?.Delta);
        Assert.False(fixture.First.Services.GetRequiredService<TokenBucketStore>().IsDegraded);
        Assert.False(fixture.Second.Services.GetRequiredService<TokenBucketStore>().IsDegraded);
    }

    public sealed class Fixture : IAsyncLifetime
    {
        private const int Port = 6379;

        private readonly IContainer _valkey = new ContainerBuilder(
                Environment.GetEnvironmentVariable("GATEWAY_TEST_VALKEY_IMAGE") ?? "valkey/valkey:9.2.2-alpine")
            .WithPortBinding(Port, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
            .Build();

        public Replica First { get; private set; } = null!;

        public Replica Second { get; private set; } = null!;

        public async Task InitializeAsync()
        {
            await _valkey.StartAsync();
            var redis = $"{_valkey.Hostname}:{_valkey.GetMappedPublicPort(Port)},abortConnect=false";
            First = new Replica(redis);
            Second = new Replica(redis);
            await First.InitializeAsync();
            await Second.InitializeAsync();
            await First.WaitForSharedStoreAsync();
            await Second.WaitForSharedStoreAsync();
        }

        public async Task DisposeAsync()
        {
            await First.DisposeAsync();
            await Second.DisposeAsync();
            await _valkey.DisposeAsync();
        }
    }

    /// <summary>One gateway replica (its own fakes; the bucket key is the client address, the same for both).</summary>
    public sealed class Replica(string redis) : GatewayFixture
    {
        protected override void Configure(IDictionary<string, string?> settings)
        {
            settings["RateLimiting:Redis:Configuration"] = redis;
            settings["RateLimiting:Redis:Timeout"] = "00:00:02";
            settings["RateLimiting:TokenLimit"] = "3";
            settings["RateLimiting:TokensPerPeriod"] = "1";
            settings["RateLimiting:ReplenishmentPeriod"] = "01:00:00";
        }

        /// <summary>The store connects in the background; requests before that are decided locally.</summary>
        public async Task WaitForSharedStoreAsync()
        {
            var store = Services.GetRequiredService<TokenBucketStore>();
            for (var i = 0; i < 300; i++)
            {
                // Health requests are never limited and never reach the store: ask the store directly.
                var decision = await store.TakeAsync("warmup", "probe", new RateLimitingOptions.BucketOptions
                {
                    TokenLimit = 1000, TokensPerPeriod = 1000, ReplenishmentPeriod = TimeSpan.FromSeconds(1),
                }, CancellationToken.None);
                if (decision.Acquired && !store.IsDegraded)
                {
                    return;
                }

                await Task.Delay(100);
            }

            throw new TimeoutException($"The gateway never connected to Valkey ({redis}): {store.ConnectionState} {store.LastFailure}");
        }
    }
}

/// <summary>
/// Redis configured but unreachable: the gateway never fails open, it limits locally at limit / ExpectedReplicas and
/// reports the store as degraded (log + metric).
/// </summary>
public class SharedRateLimitFallbackTests(SharedRateLimitFallbackTests.Fixture gateway) : IClassFixture<SharedRateLimitFallbackTests.Fixture>
{
    [Fact]
    public async Task An_unreachable_store_falls_back_to_the_local_share_of_the_limit()
    {
        using var client = gateway.CreateClient();

        using var first = await client.GetAsync(new Uri("/kyc/api/customers", UriKind.Relative));
        using var second = await client.GetAsync(new Uri("/kyc/api/customers", UriKind.Relative));
        using var third = await client.GetAsync(new Uri("/kyc/api/customers", UriKind.Relative));

        // Limit 4 shared by 2 expected replicas: 2 per replica while the store is down.
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        var store = gateway.Services.GetRequiredService<TokenBucketStore>();
        Assert.True(store.IsShared);
        Assert.True(store.IsDegraded);
    }

    public sealed class Fixture : GatewayFixture
    {
        protected override void Configure(IDictionary<string, string?> settings)
        {
            var nowhere = FakeService.UnusedAddress();
            settings["RateLimiting:Redis:Configuration"] = $"127.0.0.1:{nowhere.Port},abortConnect=false,connectTimeout=200";
            settings["RateLimiting:ExpectedReplicas"] = "2";
            settings["RateLimiting:TokenLimit"] = "4";
            settings["RateLimiting:TokensPerPeriod"] = "2";
            settings["RateLimiting:ReplenishmentPeriod"] = "01:00:00";
        }
    }
}
