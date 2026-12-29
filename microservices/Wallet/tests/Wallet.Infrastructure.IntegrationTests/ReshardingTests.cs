using Mehedi.Application.SharedKernel.Enums;
using Mehedi.EventBus;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wallet.Application.Idempotency;
using Wallet.Application.Sagas;
using Wallet.Application.Sharding;
using Wallet.Application.UseCases.TopUps.Commands;
using Wallet.Application.UseCases.Transfers.Commands;
using Wallet.Application.UseCases.Wallets.Commands;
using Wallet.Application.UseCases.Wallets.Queries;
using Wallet.Application.UseCases.Withdrawals.Commands;
using Wallet.Infrastructure.Sharding;
using static Wallet.Infrastructure.IntegrationTests.ReshardingFixture;

namespace Wallet.Infrastructure.IntegrationTests;

/// <summary>
/// S3 (docs/design/11-postgres-sharding-plan.md, section 6): <c>wallet-reshard</c> moves virtual shards from
/// <c>wallet_01</c> to <c>wallet_02</c> with money in them and work in flight, through a stop and a crash, and undoes a
/// move before its flip.
/// </summary>
[Trait("Category", "Integration")]
public sealed class ReshardingTests(ReshardingFixture db, Xunit.Abstractions.ITestOutputHelper log) : IClassFixture<ReshardingFixture>
{
    private static readonly int[] Moving = [.. Enumerable.Range(32, 16)]; // 32-47
    private static readonly int[] Staying = [.. Enumerable.Range(0, 16)];
    private static readonly int[] RolledBack = [.. Enumerable.Range(56, 8)];

    private static readonly string[] Tables =
    [
        "verified_customers", "wallets", "holds", "ledger_entries", "transfers", "top_ups", "withdrawals", "idempotency_keys",
        "transfer_receipts",
    ];

    [Fact]
    public async Task A_move_stopped_at_the_fence_and_crashed_while_draining_resumes_and_loses_or_doubles_nothing()
    {
        // Money on both sides of the boundary, a fast-path transfer that will straddle it, one inside it, a transfer
        // still in screening, a withdrawal waiting for its payout and a wallet from before sharding (a UUIDv7 id).
        var (a, customerA) = await OpenAsync(Moving);
        var (b, _) = await OpenAsync(Moving);
        var (c, _) = await OpenAsync(Staying);
        var funded = await FundAsync(a, 10_000, "fund-a");
        await FundAsync(b, 5_000, "fund-b");
        await FundAsync(c, 2_000, "fund-c");
        var crossing = await TransferAsync(a, c, 1_000, "t-crossing", complete: true);
        await TransferAsync(a, b, 500, "t-inside", complete: true);
        var inFlight = await TransferAsync(b, c, 700, "t-in-flight", complete: false);
        var withdrawal = (await db.SendAsync(new RequestWithdrawalCommand(a, 300, "OK-1", "w-a"))).Value.Body!.WithdrawalId;
        var legacy = await LegacyWalletAsync(Moving);

        await db.PublishOutboxAsync(Source);
        var rowsBefore = await RowsAsync(Source, Moving);
        var moneyBefore = await TotalBalanceAsync();

        var (planned, plan) = await db.ReshardAsync("plan", "--vshards", "32-47", "--to", Target);
        Assert.True(planned == 0, plan);
        Assert.Contains("fast-path transfers to re-clear (their two wallets end up apart): 1", plan, StringComparison.Ordinal);

        // 1. Stopped once fenced: frozen in the map, fenced in the database.
        var (stopped, first) = await db.ReshardAsync("move", "--vshards", "32-47", "--to", Target, "--until", "fenced");
        Assert.True(stopped == 0, first);
        Assert.Equal("fenced", await MoveStateAsync());
        Assert.True(db.Map.IsFrozen(VirtualShard.Of(customerA)));
        await Assert.ThrowsAsync<ShardFrozenException>(() => db.SendAsync(new TopUpWalletCommand(a, 100, "while-frozen")));
        var fenced = await Assert.ThrowsAsync<PostgresException>(() =>
            db.ExecuteAsync(Source, "UPDATE wallets SET version = version WHERE id = @id", ("id", a)));
        Assert.Equal("WR503", fenced.SqlState);

        // The rest of the shard goes on; this top-up's outbox message is from after the fence and not yet published.
        Assert.Equal(ResultStatus.Ok, (await db.SendAsync(new TopUpWalletCommand(c, 100, "c-while-frozen"))).Status);

        // 2. Crashed while draining the source outbox (no relay runs here): the move stays fenced, still frozen.
        using (var crash = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => db.ReshardAsync(crash.Token, "move"));
        }

        Assert.Equal("fenced", await MoveStateAsync());
        Assert.True(db.Map.IsFrozen(VirtualShard.Of(customerA)));

        // 3. Resumed once the relay has published: re-clear, drain, catch up, verify, flip, cleanup.
        await db.PublishOutboxAsync(Source);
        var (resumed, second) = await db.ReshardAsync("move");
        log.WriteLine(first + second);
        Assert.True(resumed == 0, second);
        Assert.Contains("resuming at state 'fenced'", second, StringComparison.Ordinal);
        Assert.Equal("done", await MoveStateAsync());
        Assert.False(db.Map.AnyFrozen);
        Assert.Equal(Target, db.Map.OfCustomer(customerA).Name);
        Assert.Equal(Source, db.Map[VirtualShard.Restore(Staying[0])].Name);

        // Every row moved once: none left on the source, all on the target (plus the straddling transfer's one clearing
        // line on the moving side).
        var rowsAfter = await RowsAsync(Target, Moving);
        foreach (var table in Tables)
        {
            Assert.Equal(0L, (await RowsAsync(Source, Moving))[table]);
            Assert.True(rowsBefore[table] + (table == "ledger_entries" ? 1 : 0) == rowsAfter[table], $"{table}: {rowsBefore[table]} before, {rowsAfter[table]} after");
        }

        // No money lost or made: the same total, each shard's ledger sums to zero, both clearing balances reconcile.
        Assert.Equal(moneyBefore, await TotalBalanceAsync());
        foreach (var shard in new[] { Source, Target })
        {
            Assert.Equal(0m, await db.ScalarAsync<decimal>(shard, "SELECT coalesce(sum(amount_minor), 0) FROM ledger_entries"));
        }

        Assert.True(await db.ScalarAsync<bool>(Target, "SELECT via_clearing FROM transfers WHERE id = @id", ("id", crossing)));
        await AssertReconciledAsync();

        // An accepted request replayed after the move answers as before, from the target, and changes nothing.
        var replay = await db.SendAsync(new TopUpWalletCommand(a, 10_000, "fund-a"));
        Assert.Equal((IdempotentOutcome.Replayed, funded), (replay.Value.Outcome, replay.Value.Body!.TopUpId));
        Assert.Equal(1L, await db.ScalarAsync<long>(Target, "SELECT count(*) FROM top_ups WHERE wallet_id = @id", ("id", a)));
        Assert.Equal(ResultStatus.Ok, (await db.SendAsync(new TopUpWalletCommand(a, 100, "while-frozen"))).Status); // refused then, works now

        // The transfer in screening now crosses shards: it settles in two legs.
        Assert.Equal(ResultStatus.Ok, (await db.SendAsync(new CompleteTransferCommand(inFlight))).Status);
        Assert.Equal("Settling", await db.ScalarAsync<string>(Target, "SELECT status FROM transfers WHERE id = @id", ("id", inFlight)));
        await DeliverAsync(Target, inFlight, "wallet.transfer-credit-requested.v1");
        await DeliverAsync(Source, inFlight, "wallet.transfer-credited.v1");
        Assert.Equal("Completed", await db.ScalarAsync<string>(Target, "SELECT status FROM transfers WHERE id = @id", ("id", inFlight)));

        // The withdrawal's payout answer lands on the target; the old wallet is found by its old id.
        Assert.Equal(ResultStatus.Ok, (await db.SendAsync(new CompleteWithdrawalCommand(withdrawal))).Status);
        Assert.Equal("Completed", await db.ScalarAsync<string>(Target, "SELECT status FROM withdrawals WHERE id = @id", ("id", withdrawal)));
        Assert.Equal(ResultStatus.Ok, (await db.SendAsync(new GetWalletQuery(legacy))).Status);
        Assert.Equal(1L, await db.ScalarAsync<long>(Target, "SELECT count(*) FROM wallets WHERE id = @id", ("id", legacy)));

        await AssertReconciledAsync();
        var (status, report) = await db.ReshardAsync("status");
        log.WriteLine(report);
        Assert.True(status == 0, report);
    }

    [Fact]
    public async Task A_move_rolled_back_before_its_flip_leaves_everything_where_it_was()
    {
        var (wallet, customer) = await OpenAsync(RolledBack);
        await FundAsync(wallet, 1_000, "fund-rollback");
        await db.PublishOutboxAsync(Source);

        var (synced, output) = await db.ReshardAsync("move", "--vshards", "56-63", "--to", Target, "--until", "synced");
        Assert.True(synced == 0, output);
        Assert.True(db.Map.IsFrozen(VirtualShard.Of(customer)));
        Assert.True((await RowsAsync(Target, RolledBack))["wallets"] > 0);

        var (rolledBack, undone) = await db.ReshardAsync("rollback");
        Assert.True(rolledBack == 0, undone);
        Assert.Equal("rolled_back", await MoveStateAsync());
        Assert.False(db.Map.IsFrozen(VirtualShard.Of(customer)));
        Assert.Equal(Source, db.Map.OfCustomer(customer).Name);
        Assert.All((await RowsAsync(Target, RolledBack)).Values, rows => Assert.Equal(0L, rows));
        Assert.Equal(ResultStatus.Ok, (await db.SendAsync(new TopUpWalletCommand(wallet, 100, "after-rollback"))).Status);
        Assert.Equal(0L, await db.ScalarAsync<long>(Source, "SELECT count(*) FROM pg_replication_slots"));
    }

    private async Task<(Guid Wallet, Guid Customer)> OpenAsync(IReadOnlyCollection<int> virtualShards)
    {
        var customer = CustomerIn(virtualShards);
        return ((await db.SendAsync(new OpenWalletCommand(customer, DateTime.UtcNow))).Value, customer);
    }

    private async Task<Guid> FundAsync(Guid wallet, long amount, string key)
    {
        var topUp = (await db.SendAsync(new TopUpWalletCommand(wallet, amount, key))).Value.Body!.TopUpId;
        Assert.Equal(ResultStatus.Ok, (await db.SendAsync(new CompleteTopUpCommand(topUp, amount, "BDT", "test-card"))).Status);
        return topUp;
    }

    private async Task<Guid> TransferAsync(Guid from, Guid to, long amount, string key, bool complete)
    {
        var accepted = await db.SendAsync(new RequestTransferCommand(from, to, amount, key));
        Assert.Equal(ResultStatus.Ok, accepted.Status);
        var transfer = accepted.Value.Body!.TransferId;
        if (complete)
        {
            Assert.Equal(ResultStatus.Ok, (await db.SendAsync(new CompleteTransferCommand(transfer))).Status);
        }

        return transfer;
    }

    // A wallet opened before sharding: a UUIDv7 id, written as the ShardReady backfill left it.
    private async Task<Guid> LegacyWalletAsync(IReadOnlyCollection<int> virtualShards)
    {
        var customer = CustomerIn(virtualShards);
        var wallet = Guid.CreateVersion7();
        await db.ExecuteAsync(Source,
            """
            INSERT INTO verified_customers (customer_id, verified_on, version, vshard) VALUES (@c, now(), 0, @v);
            INSERT INTO wallets (id, customer_id, opened_on, status, version, balance_minor, currency, vshard)
              VALUES (@w, @c, now(), 'Active', 0, 0, 'BDT', @v);
            """,
            ("c", customer), ("w", wallet), ("v", (short)VirtualShard.Of(customer).Value));
        Assert.Equal(ResultStatus.Ok, (await db.SendAsync(new GetWalletQuery(wallet))).Status);
        return wallet;
    }

    private async Task<Dictionary<string, long>> RowsAsync(string database, IReadOnlyCollection<int> virtualShards)
    {
        var rows = new Dictionary<string, long>();
        foreach (var table in Tables)
        {
            rows[table] = await db.ScalarAsync<long>(database, $"SELECT count(*) FROM {table} WHERE vshard = ANY(@m)",
                ("m", virtualShards.Select(value => (short)value).ToArray()));
        }

        return rows;
    }

    // Every wallet's balance, each counted on the shard that holds it in the map.
    private async Task<long> TotalBalanceAsync()
    {
        long total = 0;
        foreach (var shard in db.Map.Shards)
        {
            var owned = db.Map.OwnedBy(shard) ?? [.. Enumerable.Range(0, 64).Select(value => (short)value)];
            total += (long)await db.ScalarAsync<decimal>(shard.Name, "SELECT coalesce(sum(balance_minor), 0) FROM wallets WHERE vshard = ANY(@m)", ("m", owned));
        }

        return total;
    }

    private Task<string?> MoveStateAsync() =>
        db.ScalarAsync<string>(Source, "SELECT state FROM reshard_moves ORDER BY started_on DESC LIMIT 1");

    private async Task AssertReconciledAsync()
    {
        var scopes = db.Services.GetRequiredService<IServiceScopeFactory>();
        foreach (var shard in db.Map.Shards)
        {
            await using var scope = scopes.CreateShardScope(shard);
            var statistics = await scope.ServiceProvider.GetRequiredService<IClearingReconciliationReader>()
                .ReadAsync(DateTime.UtcNow.AddMinutes(-10), CancellationToken.None);
            Assert.True(statistics.Mismatch == 0, $"{shard.Name}: clearing mismatch {statistics.Mismatch}");
        }
    }

    // An outbox row of a transfer leg, delivered as Kafka would: it routes by its key and passes the shard's inbox.
    private async Task DeliverAsync(string database, Guid transferId, string eventName)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString(database));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT \"Id\", \"Topic\", \"Key\", \"Payload\" FROM outbox_messages " +
            "WHERE \"Topic\" = 'wallet.transfer-legs' AND \"EventName\" = @name AND \"Payload\" LIKE @p", connection);
        command.Parameters.AddWithValue("name", eventName);
        command.Parameters.AddWithValue("p", $"%{transferId}%");
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync(), $"no {eventName} for {transferId} in {database}'s outbox");
        var message = new IncomingMessage(reader.GetString(1), reader.GetString(2), System.Text.Encoding.UTF8.GetBytes(reader.GetString(3)),
            new Dictionary<string, string> { [EventHeaders.EventName] = eventName, [EventHeaders.EventId] = reader.GetGuid(0).ToString() });
        var outcome = await db.Services.GetRequiredService<IMessageDispatcher>().DispatchAsync(message, "wallet", CancellationToken.None);
        Assert.Equal(DispatchOutcome.Handled, outcome);
    }
}
