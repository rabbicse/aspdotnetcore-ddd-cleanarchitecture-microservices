using System.Net;
using System.Text.Json;

namespace Gateway.API.Tests;

/// <summary>Per-client token buckets: two requests, then 429 with Retry-After; health checks are never limited.</summary>
public class RateLimitTests(RateLimitTests.Fixture gateway) : IClassFixture<RateLimitTests.Fixture>
{
    [Fact]
    public async Task A_client_over_its_limit_gets_429_with_retry_after_and_a_problem_body()
    {
        using var client = gateway.CreateClient();
        var forwarded = gateway.Kyc.Requests.Count;

        using var first = await client.GetAsync(new Uri("/kyc/api/customers", UriKind.Relative));
        using var second = await client.GetAsync(new Uri("/wallet/api/wallets/me", UriKind.Relative));
        using var third = await client.GetAsync(new Uri("/kyc/api/customers", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.NotNull(third.Headers.RetryAfter?.Delta);
        Assert.True(third.Headers.Contains("X-Correlation-Id"));
        using var problem = JsonDocument.Parse(await third.Content.ReadAsStringAsync());
        Assert.Equal(429, problem.RootElement.GetProperty("status").GetInt32());
        Assert.Equal(forwarded + 1, gateway.Kyc.Requests.Count);

        // The gateway's own health endpoints are never limited.
        using var live = await client.GetAsync(new Uri("/health/live", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }

    public sealed class Fixture : GatewayFixture
    {
        protected override void Configure(IDictionary<string, string?> settings)
        {
            settings["RateLimiting:TokenLimit"] = "2";
            settings["RateLimiting:TokensPerPeriod"] = "1";
            settings["RateLimiting:ReplenishmentPeriod"] = "01:00:00";
        }
    }
}
