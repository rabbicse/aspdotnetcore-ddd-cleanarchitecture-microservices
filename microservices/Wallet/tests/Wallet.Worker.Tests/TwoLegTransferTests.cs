using System.Text;
using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Mehedi.Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wallet.Application.IntegrationEvents.Consumed;
using Wallet.Application.Sagas;
using Wallet.Application.UseCases.TopUps.Commands;
using Wallet.Application.UseCases.Transfers.Commands;
using Wallet.Application.UseCases.Wallets.Commands;
using Wallet.Domain.Ledger;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;
using Wallet.Infrastructure.Monitoring;
using Wallet.Infrastructure.Persistence;
using Wallet.Infrastructure.Sagas;

namespace Wallet.Worker.Tests;

/// <summary>
/// The two-leg transfer through the worker's consumers (<c>Wallet:Sharding:ForceTwoLegTransfers=true</c>, one shard):
/// the outbox's <c>wallet.transfer-legs</c> messages are delivered back to the dispatcher as Kafka would, so the debit
/// leg, the credit leg and its answer each run behind the inbox in a transaction of their own.
/// </summary>
public class TwoLegTransferTests(TwoLegWalletWorkerFactory factory) : IClassFixture<TwoLegWalletWorkerFactory>
{
    private const string Legs = "wallet.transfer-legs";

    [Fact]
    public async Task A_cleared_transfer_settles_in_two_legs_and_the_clearing_account_nets_to_zero()
    {
        var (senderId, recipientId, transferId) = await RequestTransferAsync();

        await ClearAsync(transferId);
        Assert.Equal(TransferStatus.Settling, (await TransferAsync(transferId)).Status);
        Assert.Equal(2_500, await ClearingOfAsync(transferId));
        Assert.Equal(7_500, (await WalletAsync(senderId)).Balance.MinorUnits);
        var request = await SingleLegAsync(transferId, "wallet.transfer-credit-requested.v1");
        Assert.Equal((await WalletAsync(recipientId)).CustomerId.ToString(), request.Key); // routes to the recipient's shard

        await DeliverAsync(request); // the credit leg, on the recipient's shard
        Assert.Equal(2_500, (await WalletAsync(recipientId)).Balance.MinorUnits);
        Assert.Equal(0, await ClearingOfAsync(transferId));
        var receipt = await ReceiptAsync(transferId);
        Assert.Equal((TransferReceiptStatus.Credited, true), (receipt.Status, receipt.ViaClearing));
        var credited = await SingleLegAsync(transferId, "wallet.transfer-credited.v1");
        Assert.Equal((await WalletAsync(senderId)).CustomerId.ToString(), credited.Key); // back to the sender's shard

        await DeliverAsync(credited);
        Assert.Equal(TransferStatus.Completed, (await TransferAsync(transferId)).Status);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WalletDbContext>();
        var completed = await db.Set<OutboxMessage>().SingleAsync(m => m.EventName == "wallet.transfer-completed.v1" && m.Payload.Contains(transferId.ToString()));
        Assert.Equal("wallet.events", completed.Topic);
        Assert.Equal(0, await db.Set<LedgerEntry>().Where(e => e.PostingId == transferId).SumAsync(e => e.AmountMinor));
        Assert.Equal(4, await db.Set<LedgerEntry>().CountAsync(e => e.PostingId == transferId)); // two legs, two lines each
    }

    [Fact]
    public async Task A_recipient_suspended_before_the_credit_leg_is_refused_and_the_sender_refunded()
    {
        var (senderId, recipientId, transferId) = await RequestTransferAsync();
        await ClearAsync(transferId);
        await DispatchAsync("kyc.customers", "kyc.customer-rejected.v1", new CustomerRejectedIntegrationEvent((await WalletAsync(recipientId)).CustomerId));

        await DeliverAsync(await SingleLegAsync(transferId, "wallet.transfer-credit-requested.v1"));
        Assert.Equal(0, (await WalletAsync(recipientId)).Balance.MinorUnits);
        Assert.Equal(TransferReceiptStatus.Refused, (await ReceiptAsync(transferId)).Status);
        await DeliverAsync(await SingleLegAsync(transferId, "wallet.transfer-credit-refused.v1"));

        var transfer = await TransferAsync(transferId);
        Assert.Equal(TransferStatus.Rejected, transfer.Status);
        Assert.Equal(Transfer.RecipientUnavailableReason, transfer.RejectionReason);
        var sender = await WalletAsync(senderId);
        Assert.Equal(10_000, sender.Balance.MinorUnits);
        Assert.Equal(sender.Balance, sender.AvailableBalance);
        Assert.Equal(0, await ClearingOfAsync(transferId));
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WalletDbContext>();
        Assert.True(await db.Set<OutboxMessage>().AnyAsync(m => m.EventName == "wallet.transfer-rejected.v1" && m.Payload.Contains(transferId.ToString())));
        Assert.False(await db.Set<OutboxMessage>().AnyAsync(m => m.EventName == "wallet.transfer-completed.v1" && m.Payload.Contains(transferId.ToString())));
    }

    [Fact]
    public async Task Redelivered_and_repeated_legs_credit_once_and_answer_again()
    {
        var (_, recipientId, transferId) = await RequestTransferAsync();
        await ClearAsync(transferId);
        await ClearAsync(transferId); // Screening's answer again (a new event id): the transfer is already settling
        var request = await SingleLegAsync(transferId, "wallet.transfer-credit-requested.v1");

        await DeliverAsync(request);
        await DeliverAsync(request); // the same message again: skipped by the inbox
        await SendAsync(new CreditTransferCommand( // the same request under a new event id (a resend)
            transferId, (await TransferAsync(transferId)).FromWalletId, (await TransferAsync(transferId)).SenderCustomerId,
            recipientId, (await WalletAsync(recipientId)).CustomerId, 2_500, "BDT"));

        Assert.Equal(2_500, (await WalletAsync(recipientId)).Balance.MinorUnits);
        var answers = await LegsAsync(transferId, "wallet.transfer-credited.v1");
        Assert.Equal(2, answers.Count); // answered once per request, never credited twice
        foreach (var answer in answers)
        {
            await DeliverAsync(answer);
        }

        Assert.Equal(TransferStatus.Completed, (await TransferAsync(transferId)).Status);
        Assert.Equal(0, await ClearingOfAsync(transferId));
        Assert.Single(await LegsAsync(transferId, "wallet.transfer-credit-requested.v1"));
    }

    [Fact]
    public async Task A_settling_transfer_whose_credit_is_unanswered_is_asked_again_reconciled_and_reported_stuck()
    {
        var (_, _, transferId) = await RequestTransferAsync();
        await ClearAsync(transferId);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            // Settling for an hour, its credit request lost on the way.
            await scope.ServiceProvider.GetRequiredService<WalletDbContext>().Database.ExecuteSqlRawAsync(
                "UPDATE transfers SET updated_on = {0}, credit_requested_on = {0} WHERE id = {1}",
                DateTime.UtcNow.AddHours(-1), transferId);
        }

        var monitor = factory.Services.GetRequiredService<ClearingReconciliationMonitor>();
        var before = (await monitor.RefreshAsync(CancellationToken.None))["wallet"];
        Assert.True(before.Stuck >= 1);
        Assert.True(before.Settling >= 1);
        Assert.Equal(0, before.Mismatch);

        Assert.True(await factory.Services.GetRequiredService<TransferCreditResendService>().SweepAsync(CancellationToken.None) >= 1);
        var requests = await LegsAsync(transferId, "wallet.transfer-credit-requested.v1");
        Assert.Equal(2, requests.Count);
        Assert.Equal(1, (await TransferAsync(transferId)).CreditResends);

        await DeliverAsync(requests[^1]);
        await DeliverAsync(await SingleLegAsync(transferId, "wallet.transfer-credited.v1"));
        await DeliverAsync(requests[0]); // the first request arrives late: answered again, credited nothing
        Assert.Equal(TransferStatus.Completed, (await TransferAsync(transferId)).Status);

        var after = (await monitor.RefreshAsync(CancellationToken.None))["wallet"];
        Assert.Equal(0, after.Mismatch);
        Assert.Equal(before.Settling - 1, after.Settling);
    }

    [Fact]
    public async Task A_clearing_line_lost_by_hand_shows_as_a_mismatch()
    {
        var (_, _, transferId) = await RequestTransferAsync();
        await ClearAsync(transferId);
        var monitor = factory.Services.GetRequiredService<ClearingReconciliationMonitor>();
        Assert.Equal(0, (await monitor.RefreshAsync(CancellationToken.None))["wallet"].Mismatch);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<WalletDbContext>().Database.ExecuteSqlRawAsync(
                "DELETE FROM ledger_entries WHERE posting_id = {0} AND account = 'Clearing'", transferId);
        }

        Assert.Equal(-2_500, (await monitor.RefreshAsync(CancellationToken.None))["wallet"].Mismatch);

        // Put back, so the other tests of the class see a reconciled shard.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<WalletDbContext>().Database.ExecuteSqlRawAsync(
                "INSERT INTO ledger_entries (id, posting_id, kind, account, wallet_id, amount_minor, currency, created_on, vshard) " +
                "VALUES ({0}, {1}, 'Transfer', 'Clearing', NULL, 2500, 'BDT', {2}, 0)", Guid.NewGuid(), transferId, DateTime.UtcNow);
        }

        Assert.Equal(0, (await monitor.RefreshAsync(CancellationToken.None))["wallet"].Mismatch);
    }

    private async Task ClearAsync(Guid transferId) =>
        Assert.Equal(DispatchOutcome.Handled, await DispatchAsync(
            "screening.results", "screening.transfer-cleared.v1", new TransferClearedIntegrationEvent(Guid.NewGuid(), transferId)));

    private async Task<Transfer> TransferAsync(Guid transferId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<WalletDbContext>().Set<Transfer>().AsNoTracking().SingleAsync(t => t.Id == transferId);
    }

    private async Task<TransferReceipt> ReceiptAsync(Guid transferId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<WalletDbContext>().Set<TransferReceipt>().AsNoTracking().SingleAsync(r => r.Id == transferId);
    }

    private async Task<WalletAccount> WalletAsync(Guid walletId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<WalletDbContext>().Set<WalletAccount>().AsNoTracking()
            .Include(w => w.Holds).SingleAsync(w => w.Id == walletId);
    }

    // The clearing lines of one transfer: its debit leg, credit leg and refund.
    private async Task<long> ClearingOfAsync(Guid transferId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var refundId = Posting.RefundIdOf(transferId);
        return await scope.ServiceProvider.GetRequiredService<WalletDbContext>().Set<LedgerEntry>()
            .Where(e => e.Account == LedgerAccount.Clearing && (e.PostingId == transferId || e.PostingId == refundId))
            .SumAsync(e => e.AmountMinor);
    }

    private async Task<List<OutboxMessage>> LegsAsync(Guid transferId, string eventName)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var legs = await scope.ServiceProvider.GetRequiredService<WalletDbContext>().Set<OutboxMessage>().AsNoTracking()
            .Where(m => m.Topic == Legs && m.EventName == eventName)
            .ToListAsync();
        return [.. legs.Where(m => m.Payload.Contains(transferId.ToString(), StringComparison.Ordinal)).OrderBy(m => m.OccurredOnUtc)];
    }

    private async Task<OutboxMessage> SingleLegAsync(Guid transferId, string eventName) =>
        Assert.Single(await LegsAsync(transferId, eventName));

    // An outbox row delivered as the relay publishes it and Kafka hands it to the worker (same key, payload, event id).
    private Task<DispatchOutcome> DeliverAsync(OutboxMessage row) =>
        factory.Services.GetRequiredService<IMessageDispatcher>().DispatchAsync(
            new IncomingMessage(row.Topic, row.Key, Encoding.UTF8.GetBytes(row.Payload),
                new Dictionary<string, string> { [EventHeaders.EventName] = row.EventName, [EventHeaders.EventId] = row.Id.ToString() }),
            "wallet", CancellationToken.None);

    private Task<DispatchOutcome> DispatchAsync(string topic, string eventName, IntegrationEvent @event)
    {
        var serializer = factory.Services.GetRequiredService<IEventSerializer>();
        return factory.Services.GetRequiredService<IMessageDispatcher>().DispatchAsync(
            new IncomingMessage(topic, @event.EventId.ToString(), serializer.Serialize(@event, @event.GetType()),
                new Dictionary<string, string> { [EventHeaders.EventName] = eventName }),
            "wallet", CancellationToken.None);
    }

    private async Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMediator>().Send(request);
    }

    private async Task<(Guid Sender, Guid Recipient, Guid Transfer)> RequestTransferAsync()
    {
        var sender = (await SendAsync(new OpenWalletCommand(Guid.NewGuid(), DateTime.UtcNow))).Value;
        var recipient = (await SendAsync(new OpenWalletCommand(Guid.NewGuid(), DateTime.UtcNow))).Value;
        var topUp = (await SendAsync(new TopUpWalletCommand(sender, 10_000, Guid.NewGuid().ToString()))).Value.Body!.TopUpId;
        await SendAsync(new CompleteTopUpCommand(topUp, 10_000, "BDT", "seed"));
        var accepted = await SendAsync(new RequestTransferCommand(sender, recipient, 2_500, "transfer"));
        return (sender, recipient, accepted.Value.Body!.TransferId);
    }
}
