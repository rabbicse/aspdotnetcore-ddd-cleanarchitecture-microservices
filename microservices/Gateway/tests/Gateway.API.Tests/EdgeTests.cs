using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Gateway.API.Edge;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Gateway.API.Tests;

/// <summary>
/// Behind a trusted proxy (here the test client itself, on loopback) the client address comes from
/// <c>X-Forwarded-For</c>: two clients behind the web proxy get two buckets, and the service sees the real address.
/// </summary>
public class TrustedProxyTests(TrustedProxyTests.Fixture gateway) : IClassFixture<TrustedProxyTests.Fixture>
{
    [Fact]
    public async Task Two_clients_behind_a_trusted_proxy_get_two_buckets()
    {
        using var client = gateway.CreateClient();

        using var first = await SendAsync(client, "203.0.113.1");
        using var second = await SendAsync(client, "203.0.113.2");
        using var firstAgain = await SendAsync(client, "203.0.113.1");

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, firstAgain.StatusCode);
    }

    [Fact]
    public async Task The_service_sees_the_real_client_address_and_https_gets_hsts()
    {
        using var client = gateway.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/kyc/api/customers");
        request.Headers.Add("X-Forwarded-For", "198.51.100.9");
        request.Headers.Add("X-Forwarded-Proto", "https");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("198.51.100.9", gateway.Kyc.LastRequest.Headers["X-Forwarded-For"]);
        Assert.Equal("https", gateway.Kyc.LastRequest.Headers["X-Forwarded-Proto"]);
        Assert.StartsWith("max-age=", Assert.Single(response.Headers.GetValues("Strict-Transport-Security")), StringComparison.Ordinal);
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string forwardedFor)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/wallet/api/wallets/me");
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        return client.SendAsync(request);
    }

    public sealed class Fixture : GatewayFixture
    {
        protected override void Configure(IDictionary<string, string?> settings)
        {
            settings["ForwardedHeaders:Enabled"] = "true";
            settings["ForwardedHeaders:KnownProxies:0"] = "127.0.0.1";
            settings["RateLimiting:TokenLimit"] = "1";
            settings["RateLimiting:TokensPerPeriod"] = "1";
            settings["RateLimiting:ReplenishmentPeriod"] = "01:00:00";
        }
    }
}

/// <summary>From a peer that is not a trusted proxy, <c>X-Forwarded-For</c> is ignored: one bucket, whatever it claims.</summary>
public class UntrustedProxyTests(UntrustedProxyTests.Fixture gateway) : IClassFixture<UntrustedProxyTests.Fixture>
{
    [Fact]
    public async Task A_spoofed_forwarded_for_from_an_untrusted_peer_is_ignored()
    {
        using var client = gateway.CreateClient();

        using var first = await SendAsync(client, "203.0.113.1");
        using var second = await SendAsync(client, "203.0.113.2");

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        Assert.DoesNotContain("203.0.113.1", gateway.Wallet.LastRequest.Headers["X-Forwarded-For"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Plain_http_gets_no_hsts()
    {
        using var client = gateway.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.Add("X-Forwarded-Proto", "https");

        using var response = await client.SendAsync(request);

        Assert.False(response.Headers.Contains("Strict-Transport-Security"));
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string forwardedFor)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/wallet/api/wallets/me");
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        return client.SendAsync(request);
    }

    public sealed class Fixture : GatewayFixture
    {
        protected override void Configure(IDictionary<string, string?> settings)
        {
            settings["ForwardedHeaders:Enabled"] = "true";
            settings["ForwardedHeaders:KnownProxies:0"] = "10.9.9.9";
            settings["ForwardedHeaders:KnownNetworks:0"] = "192.0.2.0/24";
            settings["RateLimiting:TokenLimit"] = "1";
            settings["RateLimiting:TokensPerPeriod"] = "1";
            settings["RateLimiting:ReplenishmentPeriod"] = "01:00:00";
        }
    }
}

/// <summary>The trust list and the walk through <c>X-Forwarded-For</c>, without a server.</summary>
public class TrustedProxySetTests
{
    [Fact]
    public async Task A_proxy_host_name_is_trusted_by_its_current_address_and_an_unknown_name_trusts_nothing()
    {
        var proxies = Set(new GatewayForwardedHeadersOptions { KnownProxyHosts = ["localhost", "no-such-proxy.invalid"] });
        Assert.False(proxies.IsTrusted(IPAddress.Loopback));

        await proxies.RefreshAsync(CancellationToken.None);

        Assert.True(proxies.IsTrusted(IPAddress.Loopback));
        Assert.True(proxies.IsTrusted(IPAddress.Loopback.MapToIPv6()));
        Assert.False(proxies.IsTrusted(IPAddress.Parse("203.0.113.5")));
    }

    [Theory]
    [InlineData("198.51.100.1", "198.51.100.1")]
    [InlineData("198.51.100.1, 10.0.0.2", "198.51.100.1")]        // client, then a trusted hop: the client
    [InlineData("198.51.100.1, 203.0.113.9", "203.0.113.9")]     // the hop the trusted proxy saw is untrusted: it is the client
    [InlineData("198.51.100.1:4711", "198.51.100.1")]
    [InlineData("not-an-address", "10.0.0.1")]                   // malformed: the peer stays
    public void The_rightmost_untrusted_address_is_the_client(string forwardedFor, string expected)
    {
        var proxies = Set(new GatewayForwardedHeadersOptions { KnownNetworks = ["10.0.0.0/8"] });
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.1");
        context.Request.Headers["X-Forwarded-For"] = forwardedFor;

        TrustedForwardedHeadersMiddleware.Apply(context, proxies, forwardLimit: 3);

        Assert.Equal(IPAddress.Parse(expected), context.Connection.RemoteIpAddress);
    }

    private static TrustedProxySet Set(GatewayForwardedHeadersOptions options) =>
        new(Options.Create(options), NullLogger<TrustedProxySet>.Instance);
}

/// <summary>Response headers, read-your-writes token pass-through, and the Idempotency-Key requirement at the edge.</summary>
public class EdgeHeaderTests(GatewayFixture gateway) : IClassFixture<GatewayFixture>
{
    [Fact]
    public async Task Responses_carry_security_headers_and_no_server_header()
    {
        using var client = gateway.CreateClient();

        using var response = await client.GetAsync(new Uri("/kyc/api/customers", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.False(response.Headers.Contains("Server"));
        Assert.False(response.Headers.Contains("Strict-Transport-Security"));
    }

    [Fact]
    public async Task X_read_after_passes_both_ways_and_is_exposed_to_browsers()
    {
        using var client = gateway.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/wallet/api/wallets/w-1");
        request.Headers.Add("X-Read-After", "client-token-7");
        request.Headers.Add("Origin", "http://web.example.test");

        using var response = await client.SendAsync(request);

        Assert.Equal("client-token-7", gateway.Wallet.LastRequest.Headers["X-Read-After"]);
        Assert.Equal("svc-token-1", Assert.Single(response.Headers.GetValues("X-Read-After")));
        Assert.Contains("X-Read-After", string.Join(',', response.Headers.GetValues("Access-Control-Expose-Headers")), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("/wallet/api/transfers")]
    [InlineData("/wallet/api/withdrawals")]
    [InlineData("/wallet/api/wallets/3f2c/top-ups")]
    public async Task A_money_moving_post_without_an_idempotency_key_is_400_and_never_forwarded(string path)
    {
        using var client = gateway.CreateClient();
        var before = gateway.Wallet.Requests.Count;

        using var response = await client.PostAsync(new Uri(path, UriKind.Relative), JsonContent.Create(new { amount = 5 }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Contains("Idempotency-Key", problem.RootElement.GetProperty("title").GetString(), StringComparison.Ordinal);
        Assert.Equal(before, gateway.Wallet.Requests.Count);
    }

    [Fact]
    public async Task A_blank_key_is_refused_and_a_real_one_is_forwarded()
    {
        using var client = gateway.CreateClient();
        using var blank = new HttpRequestMessage(HttpMethod.Post, "/wallet/api/transfers") { Content = JsonContent.Create(new { amount = 5 }) };
        blank.Headers.TryAddWithoutValidation("Idempotency-Key", "  ");
        using var keyed = new HttpRequestMessage(HttpMethod.Post, "/wallet/api/transfers") { Content = JsonContent.Create(new { amount = 5 }) };
        keyed.Headers.Add("Idempotency-Key", "k-transfer-1");

        using var refused = await client.SendAsync(blank);
        using var forwarded = await client.SendAsync(keyed);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, forwarded.StatusCode);
        Assert.Equal("/api/transfers", gateway.Wallet.LastRequest.Path);
        Assert.Equal("k-transfer-1", gateway.Wallet.LastRequest.Headers["Idempotency-Key"]);
    }

    [Fact]
    public async Task Reads_and_other_posts_need_no_key()
    {
        using var client = gateway.CreateClient();

        using var read = await client.GetAsync(new Uri("/wallet/api/transfers/9", UriKind.Relative));
        using var other = await client.PostAsync(new Uri("/kyc/api/customers", UriKind.Relative), JsonContent.Create(new { firstName = "A" }));

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
    }
}

/// <summary>The strict tier on money-moving routes, per-client concurrency, and the socket cap on /realtime.</summary>
public class RateLimitTierTests(RateLimitTierTests.Fixture gateway) : IClassFixture<RateLimitTierTests.Fixture>
{
    [Fact]
    public async Task Money_moving_posts_have_their_own_small_bucket_and_reads_are_unaffected()
    {
        using var client = gateway.CreateClient();

        using var first = await PostTransferAsync(client, "k-1");
        using var second = await PostTransferAsync(client, "k-2");
        using var read = await client.GetAsync(new Uri("/wallet/api/wallets/me", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        Assert.NotNull(second.Headers.RetryAfter?.Delta);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
    }

    [Fact]
    public async Task A_client_over_its_concurrent_requests_gets_429_but_an_open_websocket_does_not_count()
    {
        using var client = gateway.CreateClient();
        var socketUri = new UriBuilder(gateway.Address) { Scheme = "ws", Path = "/realtime/ws" }.Uri;
        using var socket = await ConnectWhenFreeAsync(socketUri);

        // The socket is open; one request in flight is still allowed, a second one at the same time is not.
        var slow = client.GetAsync(new Uri("/kyc/api/slow?ms=1500", UriKind.Relative));
        await Task.Delay(300);
        using var concurrent = await client.GetAsync(new Uri("/kyc/api/customers", UriKind.Relative));
        using var slowResponse = await slow;

        Assert.Equal(HttpStatusCode.TooManyRequests, concurrent.StatusCode);
        Assert.Equal(HttpStatusCode.OK, slowResponse.StatusCode);
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
    }

    [Fact]
    public async Task A_client_may_hold_only_so_many_websockets()
    {
        var socketUri = new UriBuilder(gateway.Address) { Scheme = "ws", Path = "/realtime/ws" }.Uri;
        using var first = await ConnectWhenFreeAsync(socketUri); // a socket of another test may still be closing
        using var second = new ClientWebSocket();
        second.Options.CollectHttpResponseDetails = true;

        await Assert.ThrowsAsync<WebSocketException>(() => second.ConnectAsync(socketUri, CancellationToken.None));

        Assert.Equal(HttpStatusCode.TooManyRequests, second.HttpStatusCode);
        await first.SendAsync(Encoding.UTF8.GetBytes("still open"), WebSocketMessageType.Text, true, CancellationToken.None);
        await first.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
    }

    private static async Task<ClientWebSocket> ConnectWhenFreeAsync(Uri uri)
    {
        for (var attempt = 0; ; attempt++)
        {
            var socket = new ClientWebSocket();
            try
            {
                await socket.ConnectAsync(uri, CancellationToken.None);
                return socket;
            }
            catch (WebSocketException) when (attempt < 20)
            {
                socket.Dispose();
                await Task.Delay(100);
            }
        }
    }

    private static Task<HttpResponseMessage> PostTransferAsync(HttpClient client, string key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/wallet/api/transfers") { Content = JsonContent.Create(new { amount = 1 }) };
        request.Headers.Add("Idempotency-Key", key);
        return client.SendAsync(request);
    }

    public sealed class Fixture : GatewayFixture
    {
        protected override void Configure(IDictionary<string, string?> settings)
        {
            settings["RateLimiting:Strict:TokenLimit"] = "1";
            settings["RateLimiting:Strict:TokensPerPeriod"] = "1";
            settings["RateLimiting:Strict:ReplenishmentPeriod"] = "01:00:00";
            settings["RateLimiting:ConcurrentRequestsPerClient"] = "1";
            settings["RateLimiting:WebSocketsPerClient"] = "1";
        }
    }
}

/// <summary>Per-route request timeouts: a slow service is 504 with a problem body; the WebSocket route has none.</summary>
public class TimeoutTests(TimeoutTests.Fixture gateway) : IClassFixture<TimeoutTests.Fixture>
{
    [Fact]
    public async Task A_service_slower_than_the_route_timeout_is_504_with_a_problem_body()
    {
        using var client = gateway.CreateClient();

        using var response = await client.GetAsync(new Uri("/wallet/api/slow?ms=5000", UriKind.Relative));

        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(504, problem.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("wallet", problem.RootElement.GetProperty("service").GetString());
    }

    [Fact]
    public async Task The_realtime_route_has_no_timeout()
    {
        using var client = gateway.CreateClient();

        using var response = await client.GetAsync(new Uri("/realtime/api/slow?ms=1500", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    public sealed class Fixture : GatewayFixture
    {
        protected override void Configure(IDictionary<string, string?> settings) =>
            settings["RequestTimeouts:Policies:standard"] = "00:00:01";
    }
}
