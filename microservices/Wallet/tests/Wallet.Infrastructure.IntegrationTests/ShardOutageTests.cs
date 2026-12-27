using Mehedi.Application.SharedKernel.Enums;
using Mehedi.EventBus;
using Mehedi.Mediator;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wallet.Application;
using Wallet.Application.Sharding;
using Wallet.Application.UseCases.TopUps.Commands;
using Wallet.Application.UseCases.Transfers.Commands;
using Wallet.Application.UseCases.Wallets.Commands;
using Wallet.Infrastructure.Sharding;
using static Wallet.Infrastructure.IntegrationTests.ShardedPostgresFixture;

namespace Wallet.Infrastructure.IntegrationTests;

/// <summary>
/// Shard two's primary down (docs/design/11-postgres-sharding-plan.md, section 8, "When a shard is down"): the same
/// two databases, seen by a Wallet whose map puts shard two's primary on a port nothing listens on, and its standby on
/// the real <c>wallet_02</c> (a standby is a copy of the primary; here it is the primary's database itself).
/// </summary>
[Trait("Category", "Integration")]
public sealed class ShardOutageTests(ShardedPostgresFixture db) : IClassFixture<ShardedPostgresFixture>
{
    private const string Unreachable = "Host=127.0.0.1;Port=1;Database=wallet_02;Username=x;Password=x;Timeout=2";

    [Fact]
    public async Task A_transfer_to_a_wallet_whose_shard_is_down_is_accepted_and_credited_once_the_shard_is_back()
    {
        var (sender, recipient) = await WalletsAsync();
        await using var down = Wallet(shardTwo: Unreachable, shardTwoStandby: db.ConnectionString(ShardTwo));

        // The recipient is read on its standby: accepted, the hold on the sender's shard.
        var accepted = await SendAsync(down, new RequestTransferCommand(sender, recipient, 400, "to-a-down-shard"));
        Assert.Equal(ResultStatus.Ok, accepted.Status);
        var transferId = accepted.Value.Body!.TransferId;
        Assert.Equal("Screening", await StatusAsync(transferId));

        // Cleared: the debit leg runs on the sender's shard, which answers.
        Assert.Equal(ResultStatus.Ok, (await SendAsync(down, new CompleteTransferCommand(transferId))).Status);
        Assert.Equal("Settling", await StatusAsync(transferId));

        // The credit request waits for shard two (no failure for the transport to count, no dead letter).
        var request = await OutboxRowAsync(ShardOne, transferId, "wallet.transfer-credit-requested.v1");
        using (var patience = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DispatchAsync(down, request, patience.Token));
        }

        Assert.Equal(0L, await db.ScalarAsync<long>(ShardTwo, "SELECT balance_minor FROM wallets WHERE id = @id", ("id", recipient)));

        // Shard two is back: the same message credits the recipient, and its answer completes the transfer.
        await DispatchAsync(db.Services, request, CancellationToken.None);
        await DispatchAsync(db.Services, await OutboxRowAsync(ShardTwo, transferId, "wallet.transfer-credited.v1"), CancellationToken.None);
        Assert.Equal("Completed", await StatusAsync(transferId));
        Assert.Equal(400L, await db.ScalarAsync<long>(ShardTwo, "SELECT balance_minor FROM wallets WHERE id = @id", ("id", recipient)));
    }

    [Fact]
    public async Task A_recipient_the_standby_does_not_have_stays_an_outage_never_a_404()
    {
        var (sender, _) = await WalletsAsync();
        var unknownOnShardTwo = ShardedId.New(VirtualShard.Of(db.CustomerOn(ShardTwo)), TimeProvider.System);
        await using var down = Wallet(shardTwo: Unreachable, shardTwoStandby: db.ConnectionString(ShardTwo));

        var failure = await Record.ExceptionAsync(() => SendAsync(down, new RequestTransferCommand(sender, unknownOnShardTwo, 100, "unknown")));

        Assert.True(ShardOutage.IsUnavailable(failure), $"expected an outage, got {failure}");
        Assert.Equal(0L, await db.ScalarAsync<long>(ShardOne, "SELECT count(*) FROM transfers WHERE to_wallet_id = @id", ("id", unknownOnShardTwo)));
    }

    [Fact]
    public async Task Without_a_standby_a_transfer_to_a_down_shard_is_an_outage_and_stores_nothing()
    {
        var (sender, recipient) = await WalletsAsync();
        await using var down = Wallet(shardTwo: Unreachable, shardTwoStandby: null);

        var failure = await Record.ExceptionAsync(() => SendAsync(down, new RequestTransferCommand(sender, recipient, 100, "no-standby")));

        Assert.True(ShardOutage.IsUnavailable(failure), $"expected an outage, got {failure}");
        Assert.Equal(0L, await db.ScalarAsync<long>(ShardOne, "SELECT count(*) FROM transfers WHERE from_wallet_id = @id", ("id", sender)));
    }

    [Fact]
    public async Task A_request_on_the_down_shard_itself_is_an_outage()
    {
        var (_, recipient) = await WalletsAsync();
        await using var down = Wallet(shardTwo: Unreachable, shardTwoStandby: db.ConnectionString(ShardTwo));

        var failure = await Record.ExceptionAsync(() => SendAsync(down, new TopUpWalletCommand(recipient, 100, "top-up-on-a-down-shard")));

        Assert.True(ShardOutage.IsUnavailable(failure), $"expected an outage, got {failure}");
    }

    private async Task<(Guid Sender, Guid Recipient)> WalletsAsync()
    {
        var sender = (await db.SendAsync(new OpenWalletCommand(db.CustomerOn(ShardOne), DateTime.UtcNow))).Value;
        var recipient = (await db.SendAsync(new OpenWalletCommand(db.CustomerOn(ShardTwo), DateTime.UtcNow))).Value;
        var topUp = (await db.SendAsync(new TopUpWalletCommand(sender, 10_000, "fund"))).Value.Body!.TopUpId;
        await db.SendAsync(new CompleteTopUpCommand(topUp, 10_000, "BDT", "test-card"));
        return (sender, recipient);
    }

    // Wallet as the hosts wire it, on the fixture's databases, with shard two's primary and standby as given.
    private ServiceProvider Wallet(string shardTwo, string? shardTwoStandby)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:WalletConnection"] = db.ConnectionString(ShardOne),
                ["ConnectionStrings:Kafka"] = "localhost:1",
                ["Messaging:Outbox:RelayEnabled"] = "false",
                ["Messaging:Consumer:Enabled"] = "false",
                ["Messaging:ShardOutage:InitialBackoff"] = "00:00:00.100",
                ["Messaging:ShardOutage:MaxBackoff"] = "00:00:00.200",
                ["Wallet:Sharding:ForceTwoLegTransfers"] = "true",
                ["Wallet:Sharding:Shards:0:Name"] = ShardOne,
                ["Wallet:Sharding:Shards:0:VShards"] = "0-31",
                ["Wallet:Sharding:Shards:0:ConnectionStringName"] = "WalletConnection",
                ["Wallet:Sharding:Shards:1:Name"] = ShardTwo,
                ["Wallet:Sharding:Shards:1:VShards"] = "32-63",
                ["Wallet:Sharding:Shards:1:ConnectionString"] = shardTwo,
                ["Wallet:Sharding:Shards:1:ReadConnectionString"] = shardTwoStandby,
            })
            .Build();
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddApplications();
        services.AddWalletInfrastructureServices(configuration);
        services.AddWalletConsumers(configuration);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private static async Task<TResponse> SendAsync<TResponse>(IServiceProvider services, IRequest<TResponse> request)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMediator>().Send(request);
    }

    private Task<string?> StatusAsync(Guid transferId) =>
        db.ScalarAsync<string>(ShardOne, "SELECT status FROM transfers WHERE id = @id", ("id", transferId));

    private async Task<OutboxRow> OutboxRowAsync(string shard, Guid transferId, string eventName)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString(shard));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT \"Id\", \"Topic\", \"Key\", \"Payload\" FROM outbox_messages WHERE \"EventName\" = @name AND \"Payload\" LIKE @p", connection);
        command.Parameters.AddWithValue("name", eventName);
        command.Parameters.AddWithValue("p", $"%{transferId}%");
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync(), $"no {eventName} for {transferId} on {shard}");
        return new OutboxRow(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), eventName, reader.GetString(3));
    }

    // An outbox row as Kafka hands it to Wallet.Worker's dispatcher (the outage-aware one the hosts register).
    private static Task<DispatchOutcome> DispatchAsync(IServiceProvider services, OutboxRow row, CancellationToken cancellationToken) =>
        services.GetRequiredService<IMessageDispatcher>().DispatchAsync(
            new IncomingMessage(row.Topic, row.Key, System.Text.Encoding.UTF8.GetBytes(row.Payload),
                new Dictionary<string, string> { [EventHeaders.EventName] = row.EventName, [EventHeaders.EventId] = row.Id.ToString() }),
            "wallet", cancellationToken);

    private sealed record OutboxRow(Guid Id, string Topic, string Key, string EventName, string Payload);
}
