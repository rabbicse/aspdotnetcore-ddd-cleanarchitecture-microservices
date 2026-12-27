using Mehedi.Application.SharedKernel.Enums;
using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Mehedi.Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Wallet.Application.IntegrationEvents.Consumed;
using Wallet.Application.Sharding;
using Wallet.Application.UseCases.TopUps.Commands;
using Wallet.Application.UseCases.Wallets.Commands;
using Wallet.Application.UseCases.Wallets.Queries;
using Wallet.Infrastructure.Persistence;
using Wallet.Infrastructure.Sharding;
using static Wallet.Infrastructure.IntegrationTests.ShardedPostgresFixture;

namespace Wallet.Infrastructure.IntegrationTests;

/// <summary>
/// S0 on real PostgreSQL (docs/design/11-postgres-sharding-plan.md): the SQL twin of the shard key function, the
/// <c>ShardReady</c> backfill, and routing over two physical shards (requests, consumed messages, the outbox relays).
/// </summary>
[Trait("Category", "Integration")]
public sealed class ShardingTests(ShardedPostgresFixture db) : IClassFixture<ShardedPostgresFixture>
{
    [Fact]
    public async Task The_sql_function_computes_the_same_virtual_shard_as_the_application()
    {
        Guid[] golden =
        [
            Guid.Empty, Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff"), Guid.Parse("6b1d2c8e-0f4a-4c3e-9a51-2f7d1e0b9c44"),
            Guid.Parse("0193c1a2-7f3e-7c41-9d0a-5b2e8f1c4a77"), Guid.Parse("01234567-89ab-cdef-0123-456789abcdef"),
        ];
        var ids = golden.Concat(Enumerable.Range(0, 2_000).Select(_ => Guid.NewGuid()))
            .Concat(Enumerable.Range(0, 500).Select(_ => Guid.CreateVersion7())).ToArray();

        await using var connection = new NpgsqlConnection(db.ConnectionString(ShardOne));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT id, wallet_vshard(id) FROM unnest(@ids) AS id", connection);
        command.Parameters.AddWithValue("ids", ids);
        var computed = new Dictionary<Guid, short>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                computed[reader.GetGuid(0)] = reader.GetInt16(1);
            }
        }

        Assert.Equal(ids.Length, computed.Count);
        Assert.All(ids, id => Assert.Equal(VShardOf(id), computed[id]));
        Assert.Equal(new[] { 50, 4, 12, 39, 49 }, golden.Select(id => (int)computed[id]));
    }

    [Fact]
    public async Task The_shard_ready_migration_backfills_the_rows_from_before_sharding()
    {
        var options = new DbContextOptionsBuilder<WalletDbContext>().UseNpgsql(db.ConnectionString(BackfillDatabase)).Options;
        await using (var before = new WalletDbContext(options))
        {
            await before.GetService<IMigrator>().MigrateAsync("20261221144011_CustomerLifecycleAndVersions");
        }

        // Rows as Wallet wrote them before sharding: random customers, version 7 ids.
        Guid sender = Guid.NewGuid(), recipient = Guid.NewGuid();
        Guid senderWallet = Guid.CreateVersion7(), recipientWallet = Guid.CreateVersion7();
        Guid topUp = Guid.CreateVersion7(), transfer = Guid.CreateVersion7(), withdrawal = Guid.CreateVersion7();
        Guid transferHold = Guid.NewGuid(), withdrawalHold = Guid.NewGuid();
        Guid completed = Guid.CreateVersion7(), completedHold = Guid.NewGuid();
        await ExecuteAsync(BackfillDatabase, """
            INSERT INTO verified_customers (customer_id, verified_on, version) VALUES (@sender, now(), 0), (@recipient, now(), 0);
            INSERT INTO wallets (id, customer_id, opened_on, status, version, balance_minor, currency)
              VALUES (@senderWallet, @sender, now(), 'Active', 2, 6000, 'BDT'), (@recipientWallet, @recipient, now(), 'Active', 0, 0, 'BDT');
            INSERT INTO top_ups (id, charge_resends, created_on, customer_id, status, updated_on, version, wallet_id, amount_minor, currency)
              VALUES (@topUp, 0, now(), @sender, 'Completed', now(), 1, @senderWallet, 10000, 'BDT');
            INSERT INTO ledger_entries (id, account, amount_minor, created_on, currency, kind, posting_id, wallet_id) VALUES
              (gen_random_uuid(), 'Wallet', 10000, now(), 'BDT', 'TopUp', @topUp, @senderWallet),
              (gen_random_uuid(), 'CardGateway', -10000, now(), 'BDT', 'TopUp', @topUp, NULL);
            INSERT INTO holds (id, amount_minor, created_on, reason, reason_id, status, wallet_id) VALUES
              (@transferHold, 2500, now(), 'Transfer', @transfer, 'Active', @senderWallet),
              (@withdrawalHold, 1500, now(), 'Withdrawal', @withdrawal, 'Active', @senderWallet),
              (@completedHold, 500, now(), 'Transfer', @completed, 'Captured', @senderWallet);
            INSERT INTO transfers (id, created_on, from_wallet_id, hold_id, recipient_customer_id, sender_customer_id, status, to_wallet_id, updated_on, version, amount_minor, currency)
              VALUES (@transfer, now(), @senderWallet, @transferHold, @recipient, @sender, 'Screening', @recipientWallet, now(), 0, 2500, 'BDT'),
                     (@completed, now(), @senderWallet, @completedHold, @recipient, @sender, 'Completed', @recipientWallet, now(), 1, 500, 'BDT');
            INSERT INTO withdrawals (id, bank_account_ref, created_on, customer_id, hold_id, status, updated_on, version, wallet_id, amount_minor, currency)
              VALUES (@withdrawal, 'OK-1', now(), @sender, @withdrawalHold, 'Pending', now(), 0, @senderWallet, 1500, 'BDT');
            INSERT INTO idempotency_keys (key, created_on, expires_on, request_hash, resource_id, response_status, version) VALUES
              ('transfer:' || @senderWallet || ':k1', now(), now() + interval '1 day', 'h', @transfer, 202, 0),
              ('withdrawal:' || @senderWallet || ':k2', now(), now() + interval '1 day', 'h', NULL, NULL, 0);
            """,
            ("sender", sender), ("recipient", recipient), ("senderWallet", senderWallet), ("recipientWallet", recipientWallet),
            ("topUp", topUp), ("transfer", transfer), ("withdrawal", withdrawal),
            ("transferHold", transferHold), ("withdrawalHold", withdrawalHold), ("completed", completed), ("completedHold", completedHold));

        await using (var after = new WalletDbContext(options))
        {
            await after.Database.MigrateAsync();
        }

        var mine = VShardOf(sender);
        Assert.Equal(mine, await VShardAsync("SELECT vshard FROM verified_customers WHERE customer_id = @id", sender));
        Assert.Equal(VShardOf(recipient), await VShardAsync("SELECT vshard FROM verified_customers WHERE customer_id = @id", recipient));
        Assert.Equal(mine, await VShardAsync("SELECT vshard FROM wallets WHERE id = @id", senderWallet));
        Assert.Equal(VShardOf(recipient), await VShardAsync("SELECT vshard FROM wallets WHERE id = @id", recipientWallet));
        Assert.Equal(mine, await VShardAsync("SELECT vshard FROM top_ups WHERE id = @id", topUp));
        Assert.Equal(mine, await VShardAsync("SELECT vshard FROM transfers WHERE id = @id", transfer)); // the sender's
        Assert.Equal(mine, await VShardAsync("SELECT vshard FROM withdrawals WHERE id = @id", withdrawal));
        Assert.Equal(mine, await VShardAsync("SELECT vshard FROM holds WHERE id = @id", transferHold));
        Assert.Equal(mine, await VShardAsync("SELECT vshard FROM holds WHERE id = @id", withdrawalHold));
        Assert.Equal(2L, await db.ScalarAsync<long>(BackfillDatabase,
            "SELECT count(*) FROM ledger_entries WHERE posting_id = @id AND vshard = @v", ("id", topUp), ("v", mine)));
        Assert.Equal(2L, await db.ScalarAsync<long>(BackfillDatabase,
            "SELECT count(*) FROM idempotency_keys WHERE vshard = @v", ("v", mine)));

        // TwoLegTransfers: the completed transfer got its receipt, on the recipient's virtual shard; the one still in
        // screening got none, and nothing went through the clearing accounts.
        Assert.Equal(VShardOf(recipient), await VShardAsync(
            "SELECT vshard FROM transfer_receipts WHERE transfer_id = @id AND status = 'Credited' AND NOT via_clearing AND amount_minor = 500", completed));
        Assert.Equal(1L, await db.ScalarAsync<long>(BackfillDatabase, "SELECT count(*) FROM transfer_receipts"));
        Assert.Equal(0L, await db.ScalarAsync<long>(BackfillDatabase, "SELECT count(*) FROM transfers WHERE via_clearing"));

        // The default only filled the existing rows: a new row must say its shard.
        Assert.Equal(0L, await db.ScalarAsync<long>(BackfillDatabase,
            "SELECT count(*) FROM information_schema.columns WHERE column_name = 'vshard' AND column_default IS NOT NULL"));
        Assert.Equal(9L, await db.ScalarAsync<long>(BackfillDatabase,
            "SELECT count(*) FROM information_schema.columns WHERE column_name = 'vshard' AND is_nullable = 'NO'" +
            " AND table_name NOT IN ('legacy_ids', 'reshard_fences')")); // S3's catalog tables say a shard by design
    }

    [Fact]
    public async Task Requests_land_on_the_physical_shard_of_their_customer()
    {
        var one = db.CustomerOn(ShardOne);
        var two = db.CustomerOn(ShardTwo);

        var walletOne = (await db.SendAsync(new OpenWalletCommand(one, DateTime.UtcNow))).Value;
        var walletTwo = (await db.SendAsync(new OpenWalletCommand(two, DateTime.UtcNow))).Value;
        var topUpTwo = await FundAsync(walletTwo, 7_000, "k1");

        Assert.True(ShardedId.TryGetShard(walletTwo, out var inside));
        Assert.Equal(VirtualShard.Of(two), inside);
        Assert.Equal(1L, await CountAsync(ShardOne, "SELECT count(*) FROM wallets WHERE id = @id", walletOne));
        Assert.Equal(0L, await CountAsync(ShardTwo, "SELECT count(*) FROM wallets WHERE id = @id", walletOne));
        Assert.Equal(1L, await CountAsync(ShardTwo, "SELECT count(*) FROM wallets WHERE id = @id AND balance_minor = 7000", walletTwo));
        Assert.Equal(0L, await CountAsync(ShardOne, "SELECT count(*) FROM wallets WHERE id = @id", walletTwo));
        Assert.Equal(2L, await CountAsync(ShardTwo, "SELECT count(*) FROM ledger_entries WHERE posting_id = @id", topUpTwo));
        Assert.Equal(1L, await CountAsync(ShardTwo, "SELECT count(*) FROM idempotency_keys WHERE resource_id = @id", topUpTwo));
        Assert.Equal(1L, await CountAsync(ShardTwo, "SELECT count(*) FROM outbox_messages WHERE \"Key\" = @id::text AND \"EventName\" = 'wallet.opened.v1'", walletTwo));
        Assert.Equal(0L, await CountAsync(ShardTwo,
            "SELECT count(*) FROM (SELECT vshard FROM wallets UNION ALL SELECT vshard FROM ledger_entries UNION ALL SELECT vshard FROM top_ups) r WHERE vshard < 32", Guid.Empty));

        // Reads follow the same route.
        var read = await db.SendAsync(new GetWalletQuery(walletTwo));
        Assert.Equal(ResultStatus.Ok, read.Status);
        Assert.Equal(7_000L, read.Value.Balance);
        Assert.Equal(walletTwo, (await db.SendAsync(new GetWalletByCustomerQuery(two))).Value.Wallet!.WalletId);
    }

    [Fact]
    public async Task A_consumed_message_is_handled_on_the_shard_of_its_key_with_the_inbox_there()
    {
        var customerId = db.CustomerOn(ShardTwo);
        var verified = new CustomerVerifiedIntegrationEvent(customerId);
        var serializer = db.Services.GetRequiredService<IEventSerializer>();
        var message = new IncomingMessage(
            "kyc.customers", customerId.ToString(), serializer.Serialize(verified, verified.GetType()),
            new Dictionary<string, string> { [EventHeaders.EventName] = "kyc.customer-verified.v1" });
        var dispatcher = db.Services.GetRequiredService<IMessageDispatcher>();

        Assert.Equal(DispatchOutcome.Handled, await dispatcher.DispatchAsync(message, "wallet", CancellationToken.None));
        await dispatcher.DispatchAsync(message, "wallet", CancellationToken.None);

        Assert.Equal(1L, await CountAsync(ShardTwo, "SELECT count(*) FROM wallets WHERE customer_id = @id", customerId));
        Assert.Equal(1L, await CountAsync(ShardTwo, "SELECT count(*) FROM inbox_messages WHERE \"EventId\" = @id", verified.EventId));
        Assert.Equal(0L, await CountAsync(ShardOne, "SELECT count(*) FROM wallets WHERE customer_id = @id", customerId));
        Assert.Equal(0L, await CountAsync(ShardOne, "SELECT count(*) FROM inbox_messages WHERE \"EventId\" = @id", verified.EventId));
    }

    [Fact]
    public async Task A_unit_of_work_never_reaches_a_second_physical_shard()
    {
        var walletOne = (await db.SendAsync(new OpenWalletCommand(db.CustomerOn(ShardOne), DateTime.UtcNow))).Value;
        var walletTwo = (await db.SendAsync(new OpenWalletCommand(db.CustomerOn(ShardTwo), DateTime.UtcNow))).Value;

        await using var scope = db.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        Assert.Equal(ResultStatus.Ok, (await mediator.Send(new GetWalletQuery(walletOne))).Status);

        await Assert.ThrowsAnyAsync<ShardRoutingException>(() => mediator.Send(new GetWalletQuery(walletTwo)));
    }

    [Fact]
    public async Task Each_physical_shard_has_its_own_outbox_relay()
    {
        var customerOne = db.CustomerOn(ShardOne);
        var customerTwo = db.CustomerOn(ShardTwo);
        await db.SendAsync(new OpenWalletCommand(customerOne, DateTime.UtcNow));
        await db.SendAsync(new OpenWalletCommand(customerTwo, DateTime.UtcNow));

        var producer = new RecordingProducer();
        var relay = new OutboxRelay<WalletDbContext>(
            new ShardScopeFactory(db.Services.GetRequiredService<IServiceScopeFactory>(), db.Map.Find(ShardTwo)!),
            producer,
            db.Services.GetRequiredService<IOptions<OutboxOptions>>(),
            db.Services.GetRequiredService<OutboxMetrics>(),
            TimeProvider.System,
            NullLogger<OutboxRelay<WalletDbContext>>.Instance);
        while (await relay.RelayOnceAsync(CancellationToken.None) > 0)
        {
        }

        Assert.Contains(producer.Published, message => message.EventName == "wallet.opened.v1" && message.Payload.Mentions(customerTwo));
        Assert.DoesNotContain(producer.Published, message => message.Payload.Mentions(customerOne));
        Assert.Equal(0L, await CountAsync(ShardTwo, "SELECT count(*) FROM outbox_messages WHERE \"PublishedOnUtc\" IS NULL", Guid.Empty));
        Assert.True(await CountAsync(ShardOne, "SELECT count(*) FROM outbox_messages WHERE \"PublishedOnUtc\" IS NULL", Guid.Empty) > 0);
    }

    private async Task<Guid> FundAsync(Guid walletId, long amount, string key)
    {
        var accepted = await db.SendAsync(new TopUpWalletCommand(walletId, amount, key));
        var topUpId = accepted.Value.Body!.TopUpId;
        Assert.Equal(ResultStatus.Ok, (await db.SendAsync(new CompleteTopUpCommand(topUpId, amount, "BDT", "test-card"))).Status);
        return topUpId;
    }

    private Task<long> CountAsync(string database, string sql, Guid id) => db.ScalarAsync<long>(database, sql, ("id", id));

    private Task<short> VShardAsync(string sql, Guid id) => db.ScalarAsync<short>(BackfillDatabase, sql, ("id", id));

    private async Task ExecuteAsync(string database, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString(database));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private sealed class RecordingProducer : IEventProducer
    {
        public List<(string EventName, string Payload)> Published { get; } = [];

        public Task PublishAsync(OutgoingMessage message, CancellationToken cancellationToken = default)
        {
            lock (Published)
            {
                Published.Add((message.EventName, System.Text.Encoding.UTF8.GetString(message.Payload.Span)));
            }

            return Task.CompletedTask;
        }
    }
}

internal static class PayloadExtensions
{
    public static bool Mentions(this string payload, Guid id) => payload.Contains(id.ToString(), StringComparison.OrdinalIgnoreCase);
}
