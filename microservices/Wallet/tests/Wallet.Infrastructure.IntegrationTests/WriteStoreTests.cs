using Mehedi.Application.SharedKernel.Enums;
using Mehedi.Core.SharedKernel;
using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wallet.Application.Abstractions;
using Wallet.Application.IntegrationEvents.Consumed;
using Wallet.Application.UseCases.Transfers.Commands;
using Wallet.Application.UseCases.Wallets.Commands;
using Wallet.Application.UseCases.Withdrawals.Commands;
using Wallet.Domain.Ledger;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;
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
        a!.Credit(Money.Of(100));
        b!.Credit(Money.Of(200));

        Assert.True(await UnitOfWork(first).SaveChangesAsync());
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => UnitOfWork(second).SaveChangesAsync());

        Assert.Equal(100L, await db.ScalarAsync<long>("SELECT balance_minor FROM wallets WHERE id = @id", ("id", walletId)));
        Assert.Equal(1, await db.ScalarAsync<int>("SELECT version FROM wallets WHERE id = @id", ("id", walletId)));
    }

    [Fact]
    public async Task An_idempotency_key_is_stored_once()
    {
        var key = $"top-up:{Guid.NewGuid()}:k";
        await using var first = db.CreateScope();
        await using var second = db.CreateScope();
        first.ServiceProvider.GetRequiredService<IIdempotencyStore>().Add(new IdempotencyRecord(key, "a", 201, "{}", DateTime.UtcNow));
        second.ServiceProvider.GetRequiredService<IIdempotencyStore>().Add(new IdempotencyRecord(key, "b", 201, "{}", DateTime.UtcNow));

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
    public async Task A_top_up_writes_the_wallet_the_ledger_the_key_and_the_outbox_row_together()
    {
        var walletId = await db.OpenWalletAsync();

        var result = await db.SendAsync(new TopUpWalletCommand(walletId, 5_000, "key-1"));

        Assert.Equal(ResultStatus.Ok, result.Status);
        var topUpId = result.Value.Body!.TopUpId;
        Assert.Equal(5_000L, await db.ScalarAsync<long>("SELECT balance_minor FROM wallets WHERE id = @id", ("id", walletId)));
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT sum(amount_minor)::bigint FROM ledger_entries WHERE posting_id = @p", ("p", topUpId)));
        Assert.Equal(2L, await db.ScalarAsync<long>("SELECT count(*) FROM ledger_entries WHERE posting_id = @p", ("p", topUpId)));
        Assert.Equal(201, await db.ScalarAsync<int>(
            "SELECT response_status FROM idempotency_keys WHERE key = @k", ("k", $"top-up:{walletId}:key-1")));
        Assert.Equal(1L, await db.ScalarAsync<long>(
            "SELECT count(*) FROM outbox_messages WHERE \"EventName\" = 'wallet.topped-up.v1' AND \"Key\" = @k",
            ("k", walletId.ToString())));
    }

    [Fact]
    public async Task A_failed_save_writes_no_outbox_row()
    {
        var walletId = await db.OpenWalletAsync();
        await db.SendAsync(new TopUpWalletCommand(walletId, 5_000, "key-1"));

        // Someone changes the wallet between the load and the save of a top-up.
        await using var scope = db.CreateScope();
        var wallet = await Wallets(scope).GetAsync(walletId, CancellationToken.None);
        scope.ServiceProvider.GetRequiredService<ILedger>().Append(wallet!.TopUp(Guid.NewGuid(), Money.Of(1), TimeProvider.System));
        await db.SendAsync(new TopUpWalletCommand(walletId, 7, "key-2"));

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
        scope.ServiceProvider.GetRequiredService<ILedger>().Append(transfer!.Complete(senderWallet!, recipientWallet!, TimeProvider.System));
        await db.SendAsync(new TopUpWalletCommand(recipient, 1, "meanwhile"));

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
        await db.SendAsync(new TopUpWalletCommand(walletId, 10_000, "key-1"));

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

    private async Task<(Guid Sender, Guid Recipient, Guid TransferId)> RequestTransferAsync(long balance, long amount)
    {
        var sender = await db.OpenWalletAsync();
        var recipient = await db.OpenWalletAsync();
        await db.SendAsync(new TopUpWalletCommand(sender, balance, "seed"));
        var accepted = await db.SendAsync(new RequestTransferCommand(sender, recipient, amount, "transfer-1"));
        Assert.Equal(ResultStatus.Ok, accepted.Status);
        Assert.Equal(nameof(TransferStatus.Screening), accepted.Value.Body!.Status);
        return (sender, recipient, accepted.Value.Body.TransferId);
    }

    private static IWalletRepository Wallets(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<IWalletRepository>();

    private static IUnitOfWork UnitOfWork(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
}
