using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Yarp.ReverseProxy.Configuration;

namespace Gateway.API.Tests;

/// <summary>Routing, prefix stripping, header pass-through, errors and WebSockets, against fake services.</summary>
public class ProxyTests(GatewayFixture gateway) : IClassFixture<GatewayFixture>
{
    [Theory]
    [InlineData("/wallet/api/wallets/me", "wallet", "/api/wallets/me")]
    [InlineData("/kyc/api/customers?page=2&size=5", "kyc", "/api/customers")]
    [InlineData("/realtime/api/anything", "realtime", "/api/anything")]
    public async Task A_route_strips_its_prefix_and_reaches_its_service(string path, string service, string expectedPath)
    {
        using var client = gateway.CreateClient();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var seen = Service(service).LastRequest;
        Assert.Equal(expectedPath, seen.Path);
        Assert.Equal(path.Contains('?', StringComparison.Ordinal) ? path[path.IndexOf('?', StringComparison.Ordinal)..] : string.Empty, seen.Query);
        Assert.Equal("/" + service, seen.Headers["X-Forwarded-Prefix"]);
    }

    [Fact]
    public async Task The_wallet_activity_feed_has_its_own_read_route_in_the_normal_tier()
    {
        var route = gateway.Services.GetRequiredService<IProxyConfigProvider>().GetConfig().Routes
            .Single(candidate => candidate.RouteId == "wallet-activity");
        using var client = gateway.CreateClient();

        using var response = await client.GetAsync(new Uri("/wallet/api/wallets/w-1/activity?limit=20&pageState=AQ_-x", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var seen = gateway.Wallet.LastRequest;
        Assert.Equal(("/api/wallets/w-1/activity", "?limit=20&pageState=AQ_-x"), (seen.Path, seen.Query));
        Assert.Equal(["GET"], route.Match.Methods);
        Assert.Null(route.RateLimiterPolicy); // reads stay in the normal tier; only money-moving POSTs are "strict"
        Assert.Equal("wallet", route.ClusterId);
    }

    [Fact]
    public async Task A_path_outside_every_route_is_404()
    {
        using var client = gateway.CreateClient();

        using var response = await client.GetAsync(new Uri("/nowhere/api/things", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Authorization_idempotency_and_trace_headers_pass_through_unchanged()
    {
        using var client = gateway.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/wallet/api/wallets/w-1/top-ups")
        {
            Content = JsonContent.Create(new { amount = 100 }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "opaque.token.value");
        request.Headers.Add("Idempotency-Key", "key-123");
        request.Headers.Add("X-Correlation-Id", "corr-abc_1");
        request.Headers.Add("traceparent", "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var seen = gateway.Wallet.LastRequest;
        Assert.Equal("POST", seen.Method);
        Assert.Equal("Bearer opaque.token.value", seen.Headers["Authorization"]);
        Assert.Equal("key-123", seen.Headers["Idempotency-Key"]);
        Assert.Equal("corr-abc_1", seen.Headers["X-Correlation-Id"]);
        // Same trace: the service's span is a child of the caller's (W3C trace context).
        Assert.StartsWith("00-0af7651916cd43dd8448eb211c80319c-", seen.Headers["traceparent"], StringComparison.Ordinal);
        Assert.True(seen.Headers.ContainsKey("X-Forwarded-For"));
        Assert.Equal("http", seen.Headers["X-Forwarded-Proto"]);

        Assert.Equal("true", Assert.Single(response.Headers.GetValues("Idempotency-Replayed")));
        // The gateway's correlation id wins over the service's.
        Assert.Equal("corr-abc_1", Assert.Single(response.Headers.GetValues("X-Correlation-Id")));
    }

    [Theory]
    [InlineData("has spaces")]
    [InlineData("")]
    public async Task A_missing_or_unsafe_correlation_id_is_replaced(string sent)
    {
        using var client = gateway.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/kyc/api/customers");
        if (sent.Length > 0)
        {
            request.Headers.TryAddWithoutValidation("X-Correlation-Id", sent);
        }

        using var response = await client.SendAsync(request);

        var returned = Assert.Single(response.Headers.GetValues("X-Correlation-Id"));
        Assert.NotEqual(sent, returned);
        Assert.Matches("^[0-9a-f]{32}$", returned);
        Assert.Equal(returned, gateway.Kyc.LastRequest.Headers["X-Correlation-Id"]);
    }

    [Fact]
    public async Task A_client_cannot_spoof_forwarded_headers()
    {
        using var client = gateway.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/kyc/api/customers");
        request.Headers.Add("X-Forwarded-For", "203.0.113.7");
        request.Headers.Add("X-Forwarded-Prefix", "/evil");

        using var response = await client.SendAsync(request);

        var seen = gateway.Kyc.LastRequest;
        Assert.DoesNotContain("203.0.113.7", seen.Headers["X-Forwarded-For"], StringComparison.Ordinal);
        Assert.Equal("/kyc", seen.Headers["X-Forwarded-Prefix"]);
    }

    [Theory]
    [InlineData("/wallet/api/created", "/wallet/api/things/1?v=2")]
    [InlineData("/wallet/api/relative", "/wallet/api/things/2")]
    public async Task Location_points_back_through_the_gateway(string path, string expected)
    {
        using var client = gateway.CreateClient();

        using var response = await client.PostAsync(new Uri(path, UriKind.Relative), content: null);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(expected, response.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData("/payout/api/payouts", "payout")]
    [InlineData("/accounting/api/accounts", "accounting")]
    public async Task A_service_that_is_not_running_is_502_or_503_with_a_problem_body(string path, string service)
    {
        using var client = gateway.CreateClient();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));

        // 502 while its one destination is not yet probed; 503 (no available destination) once the readiness probe
        // has marked it unhealthy.
        Assert.Contains(response.StatusCode, new[] { HttpStatusCode.BadGateway, HttpStatusCode.ServiceUnavailable });
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal((int)response.StatusCode, problem.RootElement.GetProperty("status").GetInt32());
        Assert.Equal(service, problem.RootElement.GetProperty("service").GetString());
    }

    [Fact]
    public async Task A_body_over_the_limit_is_413_and_never_forwarded()
    {
        using var client = gateway.CreateClient();
        var before = gateway.Wallet.Requests.Count;

        using var response = await client.PostAsync(
            new Uri("/wallet/api/wallets/w-1/top-ups", UriKind.Relative),
            new StringContent(new string('x', 2048), Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal(before, gateway.Wallet.Requests.Count);
    }

    [Fact]
    public async Task A_cors_preflight_from_the_web_origin_is_answered_at_the_edge()
    {
        using var client = gateway.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Options, "/wallet/api/wallets/w-1/top-ups");
        request.Headers.Add("Origin", "http://web.example.test");
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "authorization,content-type,idempotency-key");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("http://web.example.test", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
        Assert.Contains("idempotency-key", string.Join(',', response.Headers.GetValues("Access-Control-Allow-Headers")), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Another_origin_gets_no_cors_headers()
    {
        using var client = gateway.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/kyc/api/customers");
        request.Headers.Add("Origin", "http://evil.example.test");

        using var response = await client.SendAsync(request);

        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task A_websocket_upgrade_is_proxied_to_the_realtime_service()
    {
        using var http = gateway.CreateClient();
        var uri = new UriBuilder(gateway.Address) { Scheme = "ws", Path = "/realtime/ws" }.Uri;
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("X-Correlation-Id", "ws-corr-1");

        await socket.ConnectAsync(uri, CancellationToken.None);
        await socket.SendAsync(Encoding.UTF8.GetBytes("hello"), WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);
        var buffer = new byte[64];
        var received = await socket.ReceiveAsync(buffer, CancellationToken.None);
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);

        Assert.Equal("hello", Encoding.UTF8.GetString(buffer, 0, received.Count));
        var seen = gateway.Realtime.LastRequest;
        Assert.Equal("/ws", seen.Path);
        Assert.Equal("ws-corr-1", seen.Headers["X-Correlation-Id"]);
    }

    [Fact]
    public async Task Liveness_is_200()
    {
        using var client = gateway.CreateClient();

        using var response = await client.GetAsync(new Uri("/health/live", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Readiness_lists_every_service_and_stays_200_when_optional_ones_are_down()
    {
        using var client = gateway.CreateClient();

        using var response = await client.GetAsync(new Uri("/health/ready", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var services = body.RootElement.GetProperty("services");
        foreach (var cluster in GatewayFixture.Clusters)
        {
            Assert.True(services.TryGetProperty(cluster, out _), cluster);
        }

        Assert.DoesNotContain("127.0.0.1", body.RootElement.ToString(), StringComparison.Ordinal);
    }

    private FakeService Service(string name) => name switch
    {
        "kyc" => gateway.Kyc,
        "wallet" => gateway.Wallet,
        _ => gateway.Realtime,
    };
}
