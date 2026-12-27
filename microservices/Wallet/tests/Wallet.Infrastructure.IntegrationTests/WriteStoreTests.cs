using Mehedi.Application.SharedKernel.Enums;
using Mehedi.Core.SharedKernel;
using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Wallet.Application.Abstractions;
using Wallet.Application.Idempotency;
using Wallet.Application.IntegrationEvents.Consumed;
using Wallet.Application.Sharding;
using Wallet.Application.UseCases.TopUps.Commands;
using Wallet.Application.UseCases.Transfers.Commands;
using Wallet.Application.UseCases.Wallets.Commands;
using Wallet.Application.UseCases.Withdrawals.Commands;
using Wallet.Domain.Ledger;
using Wallet.Domain.TopUps;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;
using Wallet.Domain.Withdrawals;
using Wallet.Infrastructure.Persistence;

namespace Wallet.Infrastructure.IntegrationTests;

/// <summary>The write side on a real PostgreSQL: concurrency, idempotency keys, atomic postings, outbox, inbox.</summary>
[Trait("Category", "Integration")]
public sealed class WriteStoreTests(PostgresFixture db) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Two_changes_to_one_wallet_from_the_same_version_cannot_both_commit()
    {
        var walletId = await db.OpenWalletAsync();

        await using var first = db.CreateScope();
        await using var second = db.CreateScope();
        var a = await Wallets(first).GetAsync(walletId, CancellationToken.None);
        var b = await Wallets(second).GetAsync(walletId, CancellationToken.None);
        a!.Suspend(WalletAccount.KycPendingReason, TimeProvider.System);
        b!.Close(TimeProvider.System);

        Assert.True(await UnitOfWork(first).SaveChangesAsync());
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => UnitOfWork(second).SaveChangesAsync());

        Assert.Equal("Suspended", await db.ScalarAsync<string>("SELECT status FROM wallets WHERE id = @id", ("id", walletId)));
        Assert.Equal(1, await db.ScalarAsync<int>("SELECT version FROM wallets WHERE id = @id", ("id", walletId)));
    }

    [Fact]
    public async Task An_idempotency_key_is_stored_once()
    {
        var key = $"top-up:{Guid.NewGuid()}:k";
        await using var first = db.CreateScope();
        await using var second = db.CreateScope();
        first.ServiceProvider.GetRequiredService<IIdempotencyStore>().Add(IdempotencyRecord.Completed(key, "a", ShardedId.New(VirtualShard.Restore(0), TimeProvider.System), 201, "{}", DateTime.UtcNow, TimeSpan.FromHours(24)));
        second.ServiceProvider.GetRequiredService<IIdempotencyStore>().Add(IdempotencyRecord.Completed(key, "b", ShardedId.New(VirtualShard.Restore(0), TimeProvider.System), 201, "{}", DateTime.UtcNow, TimeSpan.FromHours(24)));

        Assert.True(await UnitOfWork(first).SaveChangesAsync());
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => UnitOfWork(second).SaveChangesAsync());

        Assert.Equal("a", await db.ScalarAsync<string>("SELECT request_hash FROM idempotency_keys WHERE key = @k", ("k", key)));
    }

    [Fact]
    public async Task A_customer_gets_one_wallet()
    {
        var customerId = Guid.NewGuid();

        var first = await db.SendAsync(new OpenWalletCommand(customerId, DateTime.UtcNow));
        var again = await db.SendAsync(new OpenWalletCommand(customerId, DateTime.UtcNow));

        Assert.Equal(first.Value, again.Value);
        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM wallets WHERE customer_id = @c", ("c", customerId)));

        // The unique index stops a second wallet even when the use case is bypassed.
        await using var scope = db.CreateScope();
        scope.ServiceProvider.GetRequiredService<IWalletRepository>().Add(WalletAccount.Open(Guid.NewGuid(), customerId, TimeProvider.System));
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => UnitOfWork(scope).SaveChangesAsync());
    }

    [Fact]
    public async Task A_top_up_request_writes_the_top_up_the_key_and_the_charge_request_and_the_approval_the_posting()
    {
        var walletId = await db.OpenWalletAsync();

        var result = await db.SendAsync(new TopUpWalletCommand(walletId, 5_000, "key-1"));

        Assert.Equal(ResultStatus.Ok, result.Status);
        var topUpId = result.Value.Body!.TopUpId;
        Assert.Equal("Pending", await db.ScalarAsync<string>("SELECT status FROM top_ups WHERE id = @id", ("id", topUpId)));
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT balance_minor FROM wallets WHERE id = @id", ("id", walletId)));
        Assert.Equal(202, await db.ScalarAsync<int>(
            "SELECT response_status FROM idempotency_keys WHERE key = @k", ("k", $"top-up:{walletId}:key-1")));
        Assert.Equal(1L, await db.ScalarAsync<long>(
            "SELECT count(*) FROM outbox_messages WHERE \"EventName\" = 'wallet.card-charge-requested.v1' AND \"Topic\" = 'partners.card-charge-requests' AND \"Key\" = @k",
            ("k", topUpId.ToString())));

        Assert.Equal(ResultStatus.Ok, (await db.SendAsync(new CompleteTopUpCommand(topUpId, 5_000, "BDT", "card-1"))).Status);

        Assert.Equal("Completed", await db.ScalarAsync<string>("SELECT status FROM top_ups WHERE id = @id", ("id", topUpId)));
        Assert.Equal(5_000L, await db.ScalarAsync<long>("SELECT balance_minor FROM wallets WHERE id = @id", ("id", walletId)));
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT sum(amount_minor)::bigint FROM ledger_entries WHERE posting_id = @p", ("p", topUpId)));
        Assert.Equal(2L, await db.ScalarAsync<long>("SELECT count(*) FROM ledger_entries WHERE posting_id = @p", ("p", topUpId)));
        Assert.Equal(1L, await db.ScalarAsync<long>(
            "SELECT count(*) FROM outbox_messages WHERE \"EventName\" = 'wallet.topped-up.v1' AND \"Key\" = @k",
            ("k", walletId.ToString())));
    }

    [Fact]
    public async Task A_failed_save_writes_no_outbox_row()
    {
        var walletId = await db.OpenWalletAsync();
        await db.FundAsync(walletId, 5_000, "key-1");

        // Someone changes the wallet between the load and the save of a top-up.
        await using var scope = db.CreateScope();
        var wallet = await Wallets(scope).GetAsync(walletId, CancellationToken.None);
        var topUp = TopUp.Request(Guid.NewGuid(), wallet!, Money.Of(1), TimeProvider.System);
        scope.ServiceProvider.GetRequiredService<ILedger>().Append(
            topUp.Complete(wallet!, Money.Of(1), "meanwhile", TimeProvider.System).Posting!);
        await db.FundAsync(walletId, 7, "key-2");

        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => UnitOfWork(scope).SaveChangesAsync());

        Assert.Equal(2L, await db.ScalarAsync<long>(
            "SELECT count(*) FROM outbox_messages WHERE \"EventName\" = 'wallet.topped-up.v1' AND \"Key\" = @k",
            ("k", walletId.ToString())));
        Assert.Equal(5_007L, await db.ScalarAsync<long>("SELECT balance_minor FROM wallets WHERE id = @id", ("id", walletId)));
    }

    [Fact]
    public async Task A_cleared_transfer_posts_both_wallets_and_the_ledger_in_one_transaction()
    {
        var (sender, recipient, transferId) = await RequestTransferAsync(10_000, 2_500);
        Assert.Equal(1L, await db.ScalarAsync<long>(
            "SELECT count(*) FROM outbox_messages WHERE \"Topic\" = 'screening.requests' AND \"Key\" = @k",
            ("k", transferId.ToString())));

        var result = await db.SendAsync(new CompleteTransferCommand(transferId));

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(7_500L, await db.ScalarAsync<long>("SELECT balance_minor FROM wallets WHERE id = @id", ("id", sender)));
        Assert.Equal(2_500L, await db.ScalarAsync<long>("SELECT balance_minor FROM wallets WHERE id = @id", ("id", recipient)));
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT sum(amount_minor)::bigint FROM ledger_entries WHERE posting_id = @p", ("p", transferId)));
        Assert.Equal(-2_500L, await db.ScalarAsync<long>(
            "SELECT amount_minor FROM ledger_entries WHERE posting_id = @p AND wallet_id = @w", ("p", transferId), ("w", sender)));
        Assert.Equal("Captured", await db.ScalarAsync<string>(
            "SELECT h.status FROM holds h JOIN transfers t ON t.hold_id = h.id WHERE t.id = @t", ("t", transferId)));
        Assert.Equal("Completed", await db.ScalarAsync<string>("SELECT status FROM transfers WHERE id = @t", ("t", transferId)));
        Assert.Equal(1L, await db.ScalarAsync<long>(
            "SELECT count(*) FROM outbox_messages WHERE \"EventName\" = 'wallet.transfer-completed.v1' AND \"Key\" = @k",
            ("k", sender.ToString())));
    }

    [Fact]
    public async Task A_transfer_whose_recipient_changed_meanwhile_commits_nothing()
    {
        var (sender, recipient, transferId) = await RequestTransferAsync(10_000, 2_500);

        // The use case loads both wallets; the recipient is topped up by another request before it saves.
        await using var scope = db.CreateScope();
        var transfer = await scope.ServiceProvider.GetRequiredService<ITransferRepository>().GetAsync(transferId, CancellationToken.None);
        var senderWallet = await Wallets(scope).GetAsync(sender, CancellationToken.None);
        var recipientWallet = await Wallets(scope).GetAsync(recipient, CancellationToken.None);
        scope.ServiceProvider.GetRequiredService<ILedger>().Append(transfer!.Complete(senderWallet!, recipientWallet!, TimeProvider.System).Posting!);
        await db.FundAsync(recipient, 1, "meanwhile");

        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => UnitOfWork(scope).SaveChangesAsync());

        Assert.Equal(10_000L, await db.ScalarAsync<long>("SELECT balance_minor FROM wallets WHERE id = @id", ("id", sender)));
        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT balance_minor FROM wallets WHERE id = @id", ("id", recipient)));
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM ledger_entries WHERE posting_id = @p", ("p", transferId)));
        Assert.Equal("Screening", await db.ScalarAsync<string>("SELECT status FROM transfers WHERE id = @t", ("t", transferId)));
        Assert.Equal("Open", await db.ScalarAsync<string>(
            "SELECT h.status FROM holds h JOIN transfers t ON t.hold_id = h.id WHERE t.id = @t", ("t", transferId)));
        Assert.Equal(0L, await db.ScalarAsync<long>(
            "SELECT count(*) FROM outbox_messages WHERE \"EventName\" = 'wallet.transfer-completed.v1' AND \"Key\" = @k",
            ("k", sender.ToString())));

        // The consumer's retry succeeds.
        Assert.Equal(ResultStatus.Ok, (await db.SendAsync(new CompleteTransferCommand(transferId))).Status);
        Assert.Equal(2_501L, await db.ScalarAsync<long>("SELECT balance_minor FROM wallets WHERE id = @id", ("id", recipient)));
    }

    [Fact]
    public async Task A_withdrawal_saga_runs_on_postgres()
    {
        var walletId = await db.OpenWalletAsync();
        await db.FundAsync(walletId, 10_000, "key-1");

        var accepted = await db.SendAsync(new RequestWithdrawalCommand(walletId, 4_000, "bank-ref-1", "key-2"));
        var withdrawalId = accepted.Value.Body!.WithdrawalId;
        var completed = await db.SendAsync(new CompleteWithdrawalCommand(withdrawalId));

        Assert.Equal(ResultStatus.Ok, completed.Status);
        Assert.Equal(6_000L, await db.ScalarAsync<long>("SELECT balance_minor FROM wallets WHERE id = @id", ("id", walletId)));
        Assert.Equal(4_000L, await db.ScalarAsync<long>(
            "SELECT amount_minor FROM ledger_entries WHERE posting_id = @p AND account = 'Bank'", ("p", withdrawalId)));
        Assert.Equal(1L, await db.ScalarAsync<long>(
            "SELECT count(*) FROM outbox_messages WHERE \"Topic\" = 'payout.requests' AND \"Key\" = @k",
            ("k", withdrawalId.ToString())));
    }

    [Fact]
    public async Task A_redelivered_event_is_handled_once_through_the_inbox()
    {
        var verified = new CustomerVerifiedIntegrationEvent(Guid.NewGuid());
        var serializer = db.Services.GetRequiredService<IEventSerializer>();
        var message = new IncomingMessage(
            "kyc.customers", verified.CustomerId.ToString(), serializer.Serialize(verified, verified.GetType()),
            new Dictionary<string, string> { [EventHeaders.EventName] = "kyc.customer-verified.v1" });
        var dispatcher = db.Services.GetRequiredService<IMessageDispatcher>();

        Assert.Equal(DispatchOutcome.Handled, await dispatcher.DispatchAsync(message, "wallet", CancellationToken.None));
        await dispatcher.DispatchAsync(message, "wallet", CancellationToken.None);

        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM wallets WHERE customer_id = @c", ("c", verified.CustomerId)));
        Assert.Equal(1L, await db.ScalarAsync<long>(
            "SELECT count(*) FROM inbox_messages WHERE \"EventId\" = @e", ("e", verified.EventId)));
        await using var scope = db.CreateScope();
        var opened = await scope.ServiceProvider.GetRequiredService<WalletDbContext>().Set<OutboxMessage>()
            .Where(m => m.EventName == "wallet.opened.v1")
            .ToListAsync();
        Assert.Contains(opened, m => m.Payload.Contains(verified.CustomerId.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_top_up_stores_its_key_completed_with_the_202_and_an_expiry()
    {
        var walletId = await db.OpenWalletAsync();
        var key = $"top-up:{walletId}:key-1";

        var result = await db.SendAsync(new TopUpWalletCommand(walletId, 5_000, "key-1"));

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(result.Value.Body!.TopUpId, await db.ScalarAsync<Guid>("SELECT resource_id FROM idempotency_keys WHERE key = @k", ("k", key)));
        Assert.Equal(202, await db.ScalarAsync<int>("SELECT response_status FROM idempotency_keys WHERE key = @k", ("k", key)));
        Assert.True(await db.ScalarAsync<bool>(
            "SELECT expires_on = created_on + interval '24 hours' FROM idempotency_keys WHERE key = @k", ("k", key)));
    }

    [Fact]
    public async Task The_timeout_lookup_finds_transfers_still_in_screening_since_the_cutoff()
    {
        var (_, _, transferId) = await RequestTransferAsync(10_000, 2_500);
        await db.ScalarAsync<int>("UPDATE transfers SET created_on = now() - interval '20 minutes' WHERE id = @t RETURNING 1", ("t", transferId));

        await using var scope = db.CreateScope();
        var due = await scope.ServiceProvider.GetRequiredService<ITransferRepository>()
            .FindWaitingSinceAsync(DateTime.UtcNow.AddMinutes(-10), 100, CancellationToken.None);

        Assert.Contains(transferId, due);
    }

    [Fact]
    public async Task A_wallets_history_reads_sent_transfers_and_received_receipts_newest_first_on_their_indexes()
    {
        var mine = await db.OpenWalletAsync();
        var other = await db.OpenWalletAsync();
        await db.FundAsync(mine, 10_000, "seed");
        await db.FundAsync(other, 10_000, "seed");
        var older = (await db.SendAsync(new RequestTransferCommand(mine, other, 100, "h1"))).Value.Body!.TransferId;
        var newer = (await db.SendAsync(new RequestTransferCommand(mine, other, 150, "h4"))).Value.Body!.TransferId;
        var received = (await db.SendAsync(new RequestTransferCommand(other, mine, 200, "h2"))).Value.Body!.TransferId;
        var waiting = (await db.SendAsync(new RequestTransferCommand(other, mine, 50, "h5"))).Value.Body!.TransferId;
        var withdrawal = (await db.SendAsync(new RequestWithdrawalCommand(mine, 300, "OK-1", "h3"))).Value.Body!.WithdrawalId;
        await db.ScalarAsync<int>("UPDATE transfers SET created_on = now() - interval '1 hour' WHERE id = @t RETURNING 1", ("t", older));
        Assert.Equal(ResultStatus.Ok, (await db.SendAsync(new CompleteTransferCommand(received))).Status);

        await using var scope = db.CreateScope();
        var reads = scope.ServiceProvider.GetRequiredService<IWalletReadStore>();
        var sent = await reads.GetSentTransfersAsync(mine, 10, CancellationToken.None);
        var firstSent = await reads.GetSentTransfersAsync(mine, 1, CancellationToken.None);
        var receipts = await reads.GetReceivedTransfersAsync(mine, 10, CancellationToken.None);
        var withdrawals = await reads.GetWithdrawalsAsync(mine, 0, 10, CancellationToken.None);

        Assert.Equal([newer, older], sent.Select(transfer => transfer.Id));
        Assert.Equal([newer], firstSent.Select(transfer => transfer.Id));
        // Only what reached the wallet has a receipt: the one still in screening is not listed for the recipient yet.
        var receipt = Assert.Single(receipts);
        Assert.Equal((received, other, TransferReceiptStatus.Credited), (receipt.TransferId, receipt.SenderWalletId, receipt.Status));
        Assert.DoesNotContain(receipts, item => item.TransferId == waiting);
        Assert.Equal([withdrawal], withdrawals.Select(item => item.Id));
        foreach (var index in new[] { "IX_transfers_from_wallet_id_created_on", "IX_transfer_receipts_recipient_wallet_id_decided_on", "IX_withdrawals_wallet_id_created_on" })
        {
            Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM pg_indexes WHERE indexname = @i", ("i", index)));
        }

        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM pg_indexes WHERE indexname = 'IX_transfers_to_wallet_id_created_on'"));
    }

    [Fact]
    public async Task The_cleanup_deletes_expired_keys_only()
    {
        var prefix = $"cleanup-{Guid.NewGuid():N}";
        await using (var scope = db.CreateScope())
        {
            var keys = scope.ServiceProvider.GetRequiredService<IIdempotencyStore>();
            for (var i = 0; i < 3; i++)
            {
                keys.Add(IdempotencyRecord.Completed($"{prefix}-old-{i}", "h", ShardedId.New(VirtualShard.Restore(0), TimeProvider.System), 201, "{}", DateTime.UtcNow.AddDays(-2), TimeSpan.FromHours(24)));
            }

            keys.Add(IdempotencyRecord.Completed($"{prefix}-fresh", "h", ShardedId.New(VirtualShard.Restore(0), TimeProvider.System), 201, "{}", DateTime.UtcNow, TimeSpan.FromHours(24)));
            await UnitOfWork(scope).SaveChangesAsync();
        }

        var cleanup = new IdempotencyKeyCleanupService(
            db.Services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
            Options.Create(new IdempotencyOptions { Cleanup = { BatchSize = 2 } }),
            NullLogger<IdempotencyKeyCleanupService>.Instance);

        Assert.True(await cleanup.RunOnceAsync(CancellationToken.None) >= 3);

        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM idempotency_keys WHERE key LIKE @p", ("p", prefix + "%")));
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM idempotency_keys WHERE expires_on <= now()"));
    }

    [Fact]
    public async Task The_database_refuses_a_second_posting_of_the_same_withdrawal()
    {
        var walletId = await db.OpenWalletAsync();
        var withdrawalId = Guid.NewGuid();
        await using (var scope = db.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ILedger>().Append(Posting.Withdrawal(withdrawalId, walletId, Money.Of(10), DateTime.UtcNow));
            await UnitOfWork(scope).SaveChangesAsync();
        }

        await using var again = db.CreateScope();
        again.ServiceProvider.GetRequiredService<ILedger>().Append(Posting.Withdrawal(withdrawalId, walletId, Money.Of(10), DateTime.UtcNow));
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => UnitOfWork(again).SaveChangesAsync());
    }

    private async Task<(Guid Sender, Guid Recipient, Guid TransferId)> RequestTransferAsync(long balance, long amount)
    {
        var sender = await db.OpenWalletAsync();
        var recipient = await db.OpenWalletAsync();
        await db.FundAsync(sender, balance, "seed");
        var accepted = await db.SendAsync(new RequestTransferCommand(sender, recipient, amount, "transfer-1"));
        Assert.Equal(ResultStatus.Ok, accepted.Status);
        Assert.Equal(nameof(TransferStatus.Screening), accepted.Value.Body!.Status);
        return (sender, recipient, accepted.Value.Body.TransferId);
    }

    private static IWalletRepository Wallets(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<IWalletRepository>();

    private static IUnitOfWork UnitOfWork(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
}
