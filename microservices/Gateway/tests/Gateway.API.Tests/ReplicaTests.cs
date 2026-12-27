using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Gateway.API.Proxy;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Forwarder;

namespace Gateway.API.Tests;

/// <summary>
/// A cluster with two replicas: both get traffic (power of two choices); when one dies, every request lands on the
/// survivor, the in-flight ones through a retry.
/// </summary>
public class ReplicaTests(ReplicaTests.Fixture gateway) : IClassFixture<ReplicaTests.Fixture>
{
    [Fact]
    public async Task Both_replicas_get_traffic_and_a_dead_one_sends_everything_to_the_survivor()
    {
        using var client = gateway.CreateClient();
        var firstBefore = gateway.Wallet.Requests.Count;
        var secondBefore = gateway.SecondWallet.Requests.Count;

        for (var i = 0; i < 40; i++)
        {
            using var response = await client.GetAsync(new Uri($"/wallet/api/wallets/{i}", UriKind.Relative));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.True(gateway.Wallet.Requests.Count > firstBefore, "the first replica got no request");
        Assert.True(gateway.SecondWallet.Requests.Count > secondBefore, "the second replica got no request");

        await gateway.SecondWallet.DisposeAsync();
        var survivorBefore = gateway.Wallet.Requests.Count;
        for (var i = 0; i < 20; i++)
        {
            using var response = await client.GetAsync(new Uri($"/wallet/api/wallets/after-{i}", UriKind.Relative));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Equal(survivorBefore + 20, gateway.Wallet.Requests.Count);
    }

    public sealed class Fixture : GatewayFixture
    {
        public FakeService SecondWallet { get; private set; } = null!;

        public override async Task InitializeAsync()
        {
            SecondWallet = await FakeService.StartAsync();
            await base.InitializeAsync();
        }

        protected override void Configure(IDictionary<string, string?> settings) =>
            settings["ReverseProxy:Clusters:wallet:Destinations:replica2:Address"] = SecondWallet.Address.ToString();

        public override async Task DisposeAsync()
        {
            await base.DisposeAsync();
            await SecondWallet.DisposeAsync();
        }
    }
}

/// <summary>
/// Retries on another destination, only when safe. The first destination (alphabetically) is down and health checks are
/// off, so every request tries it first.
/// </summary>
public class RetryTests(RetryTests.Fixture gateway) : IClassFixture<RetryTests.Fixture>
{
    [Fact]
    public async Task A_get_is_retried_on_the_other_destination()
    {
        using var client = gateway.CreateClient();

        using var response = await client.GetAsync(new Uri("/wallet/api/wallets/me", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("/api/wallets/me", gateway.Wallet.LastRequest.Path);
    }

    [Fact]
    public async Task A_post_with_an_idempotency_key_is_retried_with_its_body()
    {
        using var client = gateway.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/wallet/api/transfers")
        {
            Content = JsonContent.Create(new { fromWalletId = "a", toWalletId = "b", amount = 42 }),
        };
        request.Headers.Add("Idempotency-Key", "retry-key-1");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var seen = gateway.Wallet.LastRequest;
        Assert.Equal("retry-key-1", seen.Headers["Idempotency-Key"]);
        Assert.Contains("\"amount\":42", seen.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_post_without_an_idempotency_key_is_not_retried()
    {
        using var client = gateway.CreateClient();
        var before = gateway.Wallet.Requests.Count;

        using var response = await client.PostAsync(new Uri("/wallet/api/things", UriKind.Relative), JsonContent.Create(new { x = 1 }));

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal(before, gateway.Wallet.Requests.Count);
    }

    [Fact]
    public async Task A_put_is_not_retried()
    {
        using var client = gateway.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Put, "/wallet/api/things/1") { Content = JsonContent.Create(new { x = 1 }) };
        request.Headers.Add("Idempotency-Key", "put-key");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
    }

    public sealed class Fixture : GatewayFixture
    {
        protected override void Configure(IDictionary<string, string?> settings)
        {
            // "primary" (alphabetically first) is down; "secondary" is the running fake.
            settings["ReverseProxy:Clusters:wallet:Destinations:secondary:Address"] = settings["ReverseProxy:Clusters:wallet:Destinations:primary:Address"];
            settings["ReverseProxy:Clusters:wallet:Destinations:primary:Address"] = FakeService.UnusedAddress().ToString();
            settings["ReverseProxy:Clusters:wallet:LoadBalancingPolicy"] = "FirstAlphabetical";
            settings["ReverseProxy:Clusters:wallet:HealthCheck:Active:Enabled"] = "false";
            settings["ReverseProxy:Clusters:wallet:HealthCheck:Passive:Enabled"] = "false";
        }
    }
}

/// <summary>Which forwarding failures left no response behind, so a safe request may go to another replica.</summary>
public class RetryClassificationTests
{
    [Fact]
    public void A_refused_connection_and_a_connect_timeout_are_retryable_a_slow_response_is_not()
    {
        var connectTimeout = new TaskCanceledException("A connection could not be established within the configured ConnectTimeout.",
            new TimeoutException("ConnectTimeout"));

        Assert.True(SafeRetryMiddleware.IsFailureBeforeSending(new Failure(ForwarderError.Request, new HttpRequestException("refused"))));
        Assert.True(SafeRetryMiddleware.IsFailureBeforeSending(new Failure(ForwarderError.RequestTimedOut, connectTimeout)));
        Assert.False(SafeRetryMiddleware.IsFailureBeforeSending(new Failure(ForwarderError.RequestTimedOut, new OperationCanceledException())));
        Assert.False(SafeRetryMiddleware.IsFailureBeforeSending(new Failure(ForwarderError.ResponseHeaders, new HttpRequestException("reset"))));
    }

    private sealed record Failure(ForwarderError Error, Exception? Exception) : IForwarderErrorFeature;
}

/// <summary>Destination host names expand to one destination per address; IP literals and unknown names stay as they are.</summary>
public class ReplicaDestinationResolverTests
{
    private readonly ReplicaDestinationResolver _resolver = new(
        new StaticOptionsMonitor<ReplicaDiscoveryOptions>(new ReplicaDiscoveryOptions()),
        NullLogger<ReplicaDestinationResolver>.Instance);

    [Fact]
    public async Task A_host_name_becomes_one_destination_per_address_sent_with_the_original_host()
    {
        var resolved = await _resolver.ResolveDestinationsAsync(
            new Dictionary<string, DestinationConfig> { ["primary"] = new() { Address = "http://localhost:5123/" } }, CancellationToken.None);

        var (name, destination) = Assert.Single(resolved.Destinations);
        Assert.Equal("primary[127.0.0.1]", name);
        Assert.Equal("http://127.0.0.1:5123/", destination.Address);
        Assert.Equal("localhost:5123", destination.Host);
        Assert.NotNull(resolved.ChangeToken);
    }

    [Theory]
    [InlineData("http://127.0.0.1:8080/")]
    [InlineData("http://no-such-service.invalid:8080/")]
    public async Task An_ip_literal_or_a_name_that_does_not_resolve_is_kept(string address)
    {
        var resolved = await _resolver.ResolveDestinationsAsync(
            new Dictionary<string, DestinationConfig> { ["primary"] = new() { Address = address } }, CancellationToken.None);

        var (name, destination) = Assert.Single(resolved.Destinations);
        Assert.Equal("primary", name);
        Assert.Equal(address, destination.Address);
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}

/// <summary>
/// Wallet's readiness covers every physical shard, so one shard's primary down makes every replica not ready. The
/// wallet cluster's <c>HealthyOrPanic</c> keeps sending to them then: the customers of the shard that is up keep
/// working (the drill "one shard's primary down", docs/design/11-postgres-sharding-plan.md section 8).
/// </summary>
public class NoReadyReplicaTests(NoReadyReplicaTests.Fixture gateway) : IClassFixture<NoReadyReplicaTests.Fixture>
{
    [Fact]
    public async Task Wallet_requests_still_reach_the_replicas_when_none_is_ready()
    {
        using var client = gateway.CreateClient();
        gateway.Wallet.Ready = false;
        gateway.SecondWallet.Ready = false;

        // Wait until the active probes have marked both replicas down.
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            using var ready = await client.GetAsync(new Uri("/health/ready", UriKind.Relative));
            using var health = JsonDocument.Parse(await ready.Content.ReadAsStringAsync());
            if (health.RootElement.GetProperty("services").GetProperty("wallet").GetString() == "unhealthy")
            {
                break;
            }

            Assert.True(DateTime.UtcNow < deadline, "the probes never marked the wallet replicas unhealthy");
            await Task.Delay(100);
        }

        var before = gateway.Wallet.Requests.Count + gateway.SecondWallet.Requests.Count;
        for (var i = 0; i < 10; i++)
        {
            using var response = await client.GetAsync(new Uri($"/wallet/api/wallets/{i}", UriKind.Relative));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Equal(before + 10, gateway.Wallet.Requests.Count + gateway.SecondWallet.Requests.Count);
    }

    public sealed class Fixture : GatewayFixture
    {
        public FakeService SecondWallet { get; private set; } = null!;

        public override async Task InitializeAsync()
        {
            SecondWallet = await FakeService.StartAsync();
            await base.InitializeAsync();
        }

        protected override void Configure(IDictionary<string, string?> settings)
        {
            settings["ReverseProxy:Clusters:wallet:Destinations:replica2:Address"] = SecondWallet.Address.ToString();
            settings["ReverseProxy:Clusters:wallet:HealthCheck:Active:Interval"] = "00:00:00.200";
        }

        public override async Task DisposeAsync()
        {
            await base.DisposeAsync();
            await SecondWallet.DisposeAsync();
        }
    }
}
