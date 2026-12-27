using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Mehedi.Mediator;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Wallet.Application.Sharding;
using Wallet.Application.UseCases.Wallets.Commands;

namespace Wallet.API.Tests;

/// <summary>
/// A shard that cannot be reached (docs/design/11-postgres-sharding-plan.md, section 8, "When a shard is down"): the
/// request answers 503 with Retry-After, never 500; readiness and /health/shards.
/// </summary>
public class ShardOutageApiTests(UnreachableRecipientShardFactory factory)
    : IClassFixture<UnreachableRecipientShardFactory>
{
    [Fact]
    public async Task A_request_whose_shard_cannot_be_reached_is_503_with_Retry_After_not_500()
    {
        using var client = factory.CreateClient();
        var sender = await OpenWalletAsync(factory.Services);
        await factory.FundAsync(client, sender, 1_000, "fund-before-the-outage");

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/transfers", UriKind.Relative))
        {
            Content = JsonContent.Create(new { fromWalletId = sender, toWalletId = Guid.NewGuid(), amount = 100 }),
        };
        request.Headers.Add("Idempotency-Key", "to-a-down-shard");
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(5), response.Headers.RetryAfter?.Delta);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(503, problem.RootElement.GetProperty("status").GetInt32());
        Assert.DoesNotContain("08P01", problem.RootElement.ToString(), StringComparison.Ordinal); // no driver details
    }

    [Fact]
    public async Task Every_shard_is_named_on_health_shards()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/health/shards", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Healthy", body.RootElement.GetProperty("status").GetString());
        Assert.Equal("up", body.RootElement.GetProperty("shards").GetProperty("wallet").GetString());
    }

    private static async Task<Guid> OpenWalletAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new OpenWalletCommand(Guid.NewGuid(), DateTime.UtcNow))).Value;
    }
}

/// <summary>The API on SQLite whose transfers find their recipient's shard down.</summary>
public sealed class UnreachableRecipientShardFactory : WalletAPIFactory
{
    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IWalletDirectory>();
            services.AddScoped<IWalletDirectory, UnreachableShard>();
        });
    }
}

// The recipient's shard as the drill saw it: PgBouncer refuses the login.
internal sealed class UnreachableShard : IWalletDirectory
{
    public Task<RemoteWallet?> FindAsync(Guid walletId, CancellationToken cancellationToken) =>
        throw new PostgresException("server login has been failing (server_login_retry)", "ERROR", "ERROR", "08P01");
}
