using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Screening.Domain.ScreeningChecks;
using Screening.Infrastructure.Persistence;

namespace Screening.API.Tests;

public class ScreeningsApiTests(ScreeningAPIFactory factory) : IClassFixture<ScreeningAPIFactory>
{
    private static readonly DateTime Requested = new(2026, 12, 16, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task A_check_is_returned_by_id_without_the_screened_name()
    {
        var check = await SaveAsync(Customer(Guid.NewGuid(), "Ivan", "Sanctioned", Requested));
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri($"/api/screenings/{check.Id}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("ivan", body, StringComparison.OrdinalIgnoreCase);
        var dto = await response.Content.ReadFromJsonAsync<CheckBody>();
        Assert.NotNull(dto);
        Assert.Equal(check.Id, dto.Id);
        Assert.Equal("Customer", dto.Kind);
        Assert.Equal("Flagged", dto.Status);
        Assert.Equal("sanctions-match", dto.ReasonCode);
        Assert.Equal(check.CustomerId, dto.CustomerId);
    }

    [Fact]
    public async Task An_unknown_check_is_404_problem_details()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri($"/api/screenings/{Guid.NewGuid()}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task A_customers_checks_are_listed_newest_first()
    {
        var customerId = Guid.NewGuid();
        var older = await SaveAsync(Customer(customerId, "Olga", "Embargo", Requested));
        var newer = await SaveAsync(Customer(customerId, "Olga", "Rahman", Requested.AddMinutes(5)));
        await SaveAsync(Customer(Guid.NewGuid(), "Someone", "Else", Requested));
        using var client = factory.CreateClient();

        var checks = await client.GetFromJsonAsync<CheckBody[]>(new Uri($"/api/screenings?customerId={customerId}", UriKind.Relative));

        Assert.NotNull(checks);
        Assert.Equal([newer.Id, older.Id], checks.Select(c => c.Id));
        Assert.Equal(["Cleared", "Flagged"], checks.Select(c => c.Status));
    }

    [Fact]
    public async Task A_transfers_check_is_listed_by_transfer_id()
    {
        var transfer = await SaveAsync(ScreeningCheck.ScreenTransfer(
            Guid.CreateVersion7(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Money.Create(5_000_001, "BDT"), null, null,
            Guid.NewGuid(), Requested, Requested));
        using var client = factory.CreateClient();

        var checks = await client.GetFromJsonAsync<CheckBody[]>(new Uri($"/api/screenings?transferId={transfer.TransferId}", UriKind.Relative));

        var check = Assert.Single(checks!);
        Assert.Equal("Transfer", check.Kind);
        Assert.Equal("amount-over-limit", check.ReasonCode);
        Assert.Equal(5_000_001, check.Amount);
        Assert.Equal("BDT", check.Currency);
    }

    [Fact]
    public async Task An_unknown_customer_has_no_checks()
    {
        using var client = factory.CreateClient();

        var checks = await client.GetFromJsonAsync<CheckBody[]>(new Uri($"/api/screenings?customerId={Guid.NewGuid()}", UriKind.Relative));

        Assert.Empty(checks!);
    }

    [Theory]
    [InlineData("/api/screenings")]
    [InlineData("/api/screenings?customerId=6b1d2c8e-0f4a-4c3e-9a51-2f7d1e0b9c44&transferId=6b1d2c8e-0f4a-4c3e-9a51-2f7d1e0b9c45")]
    [InlineData("/api/screenings?customerId=00000000-0000-0000-0000-000000000000")]
    public async Task The_list_needs_exactly_one_filter(string path)
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    private static ScreeningCheck Customer(Guid customerId, string firstName, string lastName, DateTime at) =>
        ScreeningCheck.ScreenCustomer(
            Guid.CreateVersion7(), customerId, ScreenedName.From(firstName, lastName), DemoSanctions.Candidates,
            Guid.NewGuid(), at, at);

    private async Task<ScreeningCheck> SaveAsync(ScreeningCheck check)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ScreeningDbContext>();
        dbContext.Add(check);
        await dbContext.SaveChangesAsync();
        return check;
    }

    private sealed record CheckBody(
        Guid Id, string Kind, string Status, string? ReasonCode, Guid? CustomerId, Guid? TransferId, long? Amount, string? Currency);
}
