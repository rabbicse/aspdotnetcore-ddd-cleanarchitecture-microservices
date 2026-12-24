using Mehedi.Application.SharedKernel.Enums;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Wallet.Application;
using Wallet.Application.Abstractions;
using Wallet.Application.UseCases.Wallets.Commands;
using Wallet.Domain.Wallets;
using Wallet.Infrastructure.Persistence.Reads;
using Wallet.Infrastructure.Sharding;
using static Wallet.Infrastructure.IntegrationTests.ShardedPostgresFixture;

namespace Wallet.Infrastructure.IntegrationTests;

/// <summary>
/// S2's reads over two physical shards (docs/design/11-postgres-sharding-plan.md, section 5): the caller's wallet
/// asked of every shard, and the readiness check that covers every shard.
/// </summary>
[Trait("Category", "Integration")]
public sealed class ScatterGatherTests(ShardedPostgresFixture db) : IClassFixture<ShardedPostgresFixture>
{
    [Fact]
    public async Task The_callers_wallet_is_found_on_whichever_shard_holds_it()
    {
        var onOne = $"owner-{Guid.NewGuid():N}";
        var onTwo = $"owner-{Guid.NewGuid():N}";
        var walletOne = await OpenAsync(ShardOne, onOne);
        var walletTwo = await OpenAsync(ShardTwo, onTwo);

        Assert.Equal(walletOne, (await FindAsync(onOne))?.Id);
        Assert.Equal(walletTwo, (await FindAsync(onTwo))?.Id);
        Assert.Null(await FindAsync($"owner-{Guid.NewGuid():N}"));
    }

    [Fact]
    public async Task A_user_with_wallets_on_both_shards_gets_the_active_one_and_never_a_closed_one()
    {
        var owner = $"owner-{Guid.NewGuid():N}";
        var suspendedCustomer = db.CustomerOn(ShardOne);
        await OpenAsync(suspendedCustomer, owner);
        Assert.Equal(ResultStatus.Ok, (await db.SendAsync(new SuspendWalletCommand(suspendedCustomer, WalletAccount.KycPendingReason))).Status);
        var active = await OpenAsync(ShardTwo, owner);

        var mine = await FindAsync(owner);
        Assert.Equal((active, WalletStatus.Active), (mine?.Id, mine?.Status));

        // Closed for good on shard two: the suspended one on shard one is what is left.
        var activeCustomer = await db.ScalarAsync<Guid>(ShardTwo, "SELECT customer_id FROM wallets WHERE id = @id", ("id", active));
        Assert.Equal(ResultStatus.Ok, (await db.SendAsync(new CloseWalletCommand(activeCustomer))).Status);
        Assert.Equal(WalletStatus.Suspended, (await FindAsync(owner))?.Status);
    }

    [Fact]
    public async Task The_readiness_check_names_every_shard_and_fails_when_one_does_not_answer()
    {
        var healthy = await CheckAsync(db.Services);
        Assert.Equal(HealthStatus.Healthy, healthy.Status);
        Assert.Equal([(ShardOne, "up"), (ShardTwo, "up")], healthy.Data.Select(item => (item.Key, (string)item.Value)));

        // The same map with shard two on a port nothing listens on.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:WalletConnection"] = db.ConnectionString(ShardOne),
                ["ConnectionStrings:Kafka"] = "localhost:1",
                ["Messaging:Outbox:RelayEnabled"] = "false",
                ["Wallet:Sharding:Shards:0:Name"] = ShardOne,
                ["Wallet:Sharding:Shards:0:VShards"] = "0-31",
                ["Wallet:Sharding:Shards:0:ConnectionStringName"] = "WalletConnection",
                ["Wallet:Sharding:Shards:1:Name"] = ShardTwo,
                ["Wallet:Sharding:Shards:1:VShards"] = "32-63",
                ["Wallet:Sharding:Shards:1:ConnectionString"] = "Host=127.0.0.1;Port=1;Database=wallet_02;Username=x;Password=x;Timeout=2",
            })
            .Build();
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddApplications();
        services.AddWalletInfrastructureServices(configuration);
        await using var provider = services.BuildServiceProvider();

        var unhealthy = await CheckAsync(provider);
        Assert.Equal(HealthStatus.Unhealthy, unhealthy.Status);
        Assert.Equal([(ShardOne, "up"), (ShardTwo, "down")], unhealthy.Data.Select(item => (item.Key, (string)item.Value)));
    }

    private static async Task<HealthReportEntry> CheckAsync(IServiceProvider services) =>
        (await services.GetRequiredService<HealthCheckService>().CheckHealthAsync(check => check.Name == "db")).Entries["db"];

    private async Task<WalletAccount?> FindAsync(string ownerId)
    {
        await using var scope = db.CreateScope();
        Assert.IsType<ShardedWalletOwnerLookup>(scope.ServiceProvider.GetRequiredService<IWalletOwnerLookup>());
        var found = await scope.ServiceProvider.GetRequiredService<IWalletOwnerLookup>().FindLiveWalletAsync(ownerId, CancellationToken.None);
        Assert.Equal(ReadSource.Replica, scope.ServiceProvider.GetRequiredService<ReadRoute>().Source); // nothing fell back
        return found;
    }

    private Task<Guid> OpenAsync(string shard, string ownerId) => OpenAsync(db.CustomerOn(shard), ownerId);

    private async Task<Guid> OpenAsync(Guid customerId, string ownerId) =>
        (await db.SendAsync(new OpenWalletCommand(customerId, DateTime.UtcNow, ownerId))).Value;
}
