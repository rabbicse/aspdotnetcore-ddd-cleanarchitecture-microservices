using Wallet.Application.Abstractions;
using Wallet.Application.UseCases.Transfers.Queries;
using Wallet.Domain.Ledger;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UnitTests;

/// <summary>
/// S2's reads (docs/design/11-postgres-sharding-plan.md, section 5): a wallet's history merged from its sent transfers
/// and its receipts, and the caller's wallet picked from every shard's answer.
/// </summary>
public sealed class ShardedReadTests
{
    private static readonly DateTimeOffset Start = FixedTimeProvider.Default;

    [Fact]
    public void A_wallets_history_merges_sent_transfers_and_receipts_by_time_and_pages_the_result()
    {
        var mine = Open(Start);
        var other = Open(Start);
        Fund(other, 10_000);
        Fund(mine, 10_000);

        var sentFirst = Transfer.Request(Guid.NewGuid(), mine, other, Money.Of(100), At(1));
        var sentLater = Transfer.Request(Guid.NewGuid(), mine, other, Money.Of(300), At(3));
        var credited = Receipt(other, mine, 200, At(2));
        var refused = Receipt(other, Suspended(mine), 50, At(4));

        var all = GetWalletTransfersQueryHandler.Merge([sentLater, sentFirst], [refused, credited], offset: 0, limit: 10);
        var page = GetWalletTransfersQueryHandler.Merge([sentLater, sentFirst], [refused, credited], offset: 1, limit: 2);

        Assert.Equal([refused.TransferId, sentLater.Id, credited.TransferId, sentFirst.Id], all.Select(line => line.TransferId));
        Assert.Equal([sentLater.Id, credited.TransferId], page.Select(line => line.TransferId));

        var receivedLine = all.Single(line => line.TransferId == credited.TransferId);
        Assert.Equal((other.Id, mine.Id, 200L, "BDT", "Completed", (string?)null), (receivedLine.FromWalletId, receivedLine.ToWalletId,
            receivedLine.Amount, receivedLine.Currency, receivedLine.Status, receivedLine.RejectionReason));
        Assert.Equal(At(2).GetUtcNow().UtcDateTime, receivedLine.CreatedOn);
        var refusedLine = all.Single(line => line.TransferId == refused.TransferId);
        Assert.Equal(("Rejected", Transfer.RecipientUnavailableReason), (refusedLine.Status, refusedLine.RejectionReason));
        Assert.Equal("Screening", all.Single(line => line.TransferId == sentLater.Id).Status);
    }

    [Fact]
    public void The_callers_wallet_is_an_active_one_first_then_the_oldest_whichever_shard_answered()
    {
        var oldSuspended = Suspended(Open(Start));
        var newerActive = Open(Start.AddDays(1));
        var newestActive = Open(Start.AddDays(2));

        Assert.Same(newerActive, WalletOwnership.Preferred([null, oldSuspended, newestActive, newerActive]));
        Assert.Same(oldSuspended, WalletOwnership.Preferred([oldSuspended, null]));
        Assert.Null(WalletOwnership.Preferred([null, null]));
    }

    private static FixedTimeProvider At(int minutes) => new(Start.AddMinutes(minutes));

    private static WalletAccount Open(DateTimeOffset on) =>
        WalletAccount.Open(Guid.NewGuid(), Guid.NewGuid(), new FixedTimeProvider(on), "chabi-user", on.UtcDateTime);

    private static void Fund(WalletAccount wallet, long amount) =>
        Domain.TopUps.TopUp.Request(Guid.NewGuid(), wallet, Money.Of(amount), new FixedTimeProvider())
            .Complete(wallet, Money.Of(amount), "seed", new FixedTimeProvider());

    private static WalletAccount Suspended(WalletAccount wallet)
    {
        wallet.Suspend(WalletAccount.KycPendingReason, new FixedTimeProvider(Start.AddMinutes(10)));
        return wallet;
    }

    // The credit leg on the recipient's shard: credited when the recipient is active, refused otherwise.
    private static TransferReceipt Receipt(WalletAccount sender, WalletAccount recipient, long amount, TimeProvider clock) =>
        TransferReceipt.Credit(
            new TransferCreditRequest(Guid.NewGuid(), sender.Id, sender.CustomerId, recipient.Id, recipient.CustomerId, Money.Of(amount)),
            recipient, clock).Receipt;
}
