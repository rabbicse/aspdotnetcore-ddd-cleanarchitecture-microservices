using System.Net;
using System.Text.Json;

namespace KYC.API.Tests;

public sealed class AnalyticsApiTests(KycApiFactory factory) : IClassFixture<KycApiFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    private async Task<JsonElement> GetJsonAsync(string url, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await _client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected} but got {(int)response.StatusCode}. Body: {body}");

        using var document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task The_funnel_returns_counts_and_the_verification_rate()
    {
        var funnel = await GetJsonAsync("/api/analytics/funnel?from=2026-01-01&to=2026-02-01");

        Assert.Equal(10, funnel.GetProperty("registrations").GetInt64());
        Assert.Equal(6, funnel.GetProperty("verified").GetInt64());
        Assert.Equal(3, funnel.GetProperty("rejected").GetInt64());
        Assert.Equal(1, funnel.GetProperty("pending").GetInt64());
        Assert.Equal(0.6, funnel.GetProperty("verificationRate").GetDouble());

        var (_, period) = factory.Analytics.Calls.Last(call => call.Method == "GetFunnelAsync");
        Assert.Equal(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), period.From);
        Assert.Equal(new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), period.To);
    }

    [Fact]
    public async Task An_instant_with_an_offset_is_converted_to_utc()
    {
        await GetJsonAsync("/api/analytics/funnel?from=2026-01-01T02:00:00%2B02:00&to=2026-01-02T00:00:00Z");

        var (_, period) = factory.Analytics.Calls.Last(call => call.Method == "GetFunnelAsync");
        Assert.Equal(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), period.From);
        Assert.Equal(DateTimeKind.Utc, period.From.Kind);
    }

    [Fact]
    public async Task Verification_time_works_without_a_period()
    {
        var report = await GetJsonAsync("/api/analytics/verification-time");

        Assert.Equal(9, report.GetProperty("decided").GetInt64());
        Assert.Equal(3600, report.GetProperty("averageSeconds").GetDouble());
        Assert.Equal(1800, report.GetProperty("medianSeconds").GetDouble());
        Assert.Equal(7200, report.GetProperty("p95Seconds").GetDouble());
    }

    [Fact]
    public async Task Daily_returns_one_entry_per_day_and_event_type()
    {
        var days = await GetJsonAsync("/api/analytics/daily?from=2026-03-01&to=2026-03-08");

        Assert.Equal(2, days.GetArrayLength());
        Assert.Equal("2026-03-01", days[0].GetProperty("day").GetString());
        Assert.Equal("Created", days[0].GetProperty("eventType").GetString());
        Assert.Equal(4, days[0].GetProperty("count").GetInt64());
    }

    [Fact]
    public async Task Registrations_can_be_broken_down_by_country_and_by_age_band()
    {
        var countries = await GetJsonAsync("/api/analytics/by-country");
        var bands = await GetJsonAsync("/api/analytics/by-age-band");

        Assert.Equal("United Kingdom", countries[0].GetProperty("key").GetString());
        Assert.Equal(0.5, countries[0].GetProperty("verificationRate").GetDouble());
        Assert.Equal("25-34", Assert.Single(bands.EnumerateArray()).GetProperty("key").GetString());
    }

    [Theory]
    [InlineData("/api/analytics/funnel?from=2026-02-01&to=2026-01-01")]
    [InlineData("/api/analytics/daily?from=2024-01-01&to=2026-01-01")]
    [InlineData("/api/analytics/by-country?from=2026-01-01&to=2026-01-01")]
    [InlineData("/api/analytics/verification-time?from=not-a-date")]
    public async Task An_invalid_period_is_a_400(string url)
    {
        var problem = await GetJsonAsync(url, HttpStatusCode.BadRequest);

        Assert.True(problem.TryGetProperty("errors", out _));
    }

    [Fact]
    public async Task Disabled_analytics_answers_503()
    {
        factory.Analytics.IsEnabled = false;
        try
        {
            await GetJsonAsync("/api/analytics/funnel", HttpStatusCode.ServiceUnavailable);
        }
        finally
        {
            factory.Analytics.IsEnabled = true;
        }
    }
}
