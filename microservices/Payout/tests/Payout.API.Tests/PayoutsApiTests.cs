using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Payout.Domain.Payouts;
using Payout.Infrastructure.Persistence;
using PayoutAggregate = Payout.Domain.Payouts.Payout;

namespace Payout.API.Tests;

public class PayoutsApiTests(PayoutAPIFactory factory) : IClassFixture<PayoutAPIFactory>
{
    private static readonly DateTime Now = new(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task A_payout_is_read_by_its_id_with_the_beneficiary_masked()
    {
        var payout = await SeedSucceededAsync("OK-ACCOUNT-9876");
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri($"/api/payouts/{payout.Id}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<PayoutBody>();
        Assert.NotNull(body);
        Assert.Equal((payout.Id, payout.WithdrawalId, "Succeeded", 1, "FB-API-1"),
            (body.PayoutId, body.WithdrawalId, body.Status, body.Attempts, body.BankReference));
        Assert.Equal("***********9876", body.BeneficiaryRef);
        Assert.DoesNotContain("OK-ACCOUNT", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_payout_is_found_by_its_withdrawal()
    {
        var payout = await SeedSucceededAsync("OK-1");
        using var client = factory.CreateClient();

        var body = await client.GetFromJsonAsync<PayoutBody>(new Uri($"/api/payouts?withdrawalId={payout.WithdrawalId}", UriKind.Relative));

        Assert.NotNull(body);
        Assert.Equal(payout.Id, body.PayoutId);
    }

    [Theory]
    [InlineData("/api/payouts/7d3c2f4e-0000-4000-8000-000000000001")]
    [InlineData("/api/payouts?withdrawalId=7d3c2f4e-0000-4000-8000-000000000001")]
    public async Task An_unknown_payout_is_404_problem_details(string path)
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("/api/payouts")]
    [InlineData("/api/payouts?withdrawalId=not-a-uuid")]
    public async Task A_lookup_without_a_withdrawal_id_is_400(string path)
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private async Task<PayoutAggregate> SeedSucceededAsync(string beneficiaryRef)
    {
        var payout = PayoutAggregate.Request(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 12_345, "BDT", beneficiaryRef, Now);
        payout.BeginAttempt(Now, PayoutRetryPolicy.Default, TimeSpan.FromSeconds(30));
        payout.Succeed("FB-API-1", Now);

        using var scope = factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<PayoutDbContext>();
        dbContext.Payouts.Add(payout);
        await dbContext.SaveChangesAsync();
        return payout;
    }

    private sealed record PayoutBody(
        Guid PayoutId, Guid WithdrawalId, string BeneficiaryRef, string Status, int Attempts, string? BankReference);
}
