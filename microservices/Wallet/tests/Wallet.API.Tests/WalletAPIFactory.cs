using System.Net;
using System.Net.Http.Json;
using Mehedi.Mediator;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Wallet.Application.UseCases.TopUps.Commands;
using Wallet.Infrastructure.Persistence;

namespace Wallet.API.Tests;

/// <summary>
/// Hosts Wallet.API in-process in the <c>Testing</c> environment: telemetry off, no outbox relay, no Kafka consumer
/// (appsettings.Testing.json), and the PostgreSQL write store swapped for SQLite in memory (see KYC's
/// <c>KycApiFactory</c>).
/// </summary>
public class WalletAPIFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.UseEnvironment("Testing");
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<WalletDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<WalletDbContext>>();
            services.AddDbContext<WalletDbContext>(options => options.UseSqlite(_connection));
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        _connection.Open();
        var host = base.CreateHost(builder);
        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<WalletDbContext>().Database.EnsureCreated();
        return host;
    }

    /// <summary>
    /// Plays the card gateway's approval (<c>partners.card-charge-approved.v1</c>, which Wallet.Worker consumes) for
    /// the top-up a <c>202</c> accepted: the wallet is credited only then.
    /// </summary>
    public async Task<Guid> ApproveTopUpAsync(HttpResponseMessage accepted, long amount)
    {
        ArgumentNullException.ThrowIfNull(accepted);
        if (accepted.StatusCode != HttpStatusCode.Accepted)
        {
            throw new InvalidOperationException($"The top-up was not accepted: {(int)accepted.StatusCode}.");
        }

        var body = await accepted.Content.ReadFromJsonAsync<AcceptedTopUp>();
        await ApproveTopUpAsync(body!.TopUpId, amount);
        return body.TopUpId;
    }

    /// <summary>The approval of a top-up by id.</summary>
    public async Task ApproveTopUpAsync(Guid topUpId, long amount)
    {
        await using var scope = Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<IMediator>()
            .Send(new CompleteTopUpCommand(topUpId, amount, "BDT", "test-card"));
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException($"The approval failed: {result.Status}.");
        }
    }

    /// <summary>Posts a top-up and approves it at once: a funded wallet for the tests that move money.</summary>
    public async Task<Guid> FundAsync(HttpClient client, Guid walletId, long amount, string key)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/wallets/{walletId}/top-ups", UriKind.Relative))
        {
            Content = JsonContent.Create(new { amount }),
        };
        request.Headers.Add("Idempotency-Key", key);
        using var response = await client.SendAsync(request);
        return await ApproveTopUpAsync(response, amount);
    }

    private sealed record AcceptedTopUp(Guid TopUpId, string Status);

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _connection.Dispose();
        }
    }
}
