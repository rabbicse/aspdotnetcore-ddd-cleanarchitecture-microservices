using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Mehedi.Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wallet.Application.IntegrationEvents.Consumed;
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
using Wallet.Infrastructure.Sagas;

namespace Wallet.Worker.Tests;

/// <summary>
/// The consumers end to end inside the worker host: a message as Kafka would deliver it goes through the dispatcher,
/// the inbox and the handler into the database (SQLite in memory) and the outbox.
/// </summary>
public class ConsumerTests(WalletWorkerFactory factory) : IClassFixture<WalletWorkerFactory>
{
    [Fact]
    public async Task Customer_verified_opens_a_wallet_and_publishes_wallet_opened()
    {
        var verified = new CustomerVerifiedIntegrationEvent(Guid.NewGuid());

        Assert.Equal(DispatchOutcome.Handled, await DispatchAsync("kyc.customers", "kyc.customer-verified.v1", verified));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WalletDbContext>();
        var wallet = await db.Set<WalletAccount>().SingleAsync(w => w.CustomerId == verified.CustomerId);
        Assert.Equal(0, wallet.Balance.MinorUnits);
        var opened = await db.Set<OutboxMessage>().SingleAsync(m => m.EventName == "wallet.opened.v1" && m.Key == wallet.Id.ToString());
        Assert.Equal("wallet.events", opened.Topic);
        Assert.Contains(verified.CustomerId.ToString(), opened.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_owner_in_customer_verified_owns_the_wallet_and_stays_out_of_wallet_opened()
    {
        var verified = new CustomerVerifiedIntegrationEvent(Guid.NewGuid(), "chabi-user-42");

        await DispatchAsync("kyc.customers", "kyc.customer-verified.v1", verified);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WalletDbContext>();
        var wallet = await db.Set<WalletAccount>().SingleAsync(w => w.CustomerId == verified.CustomerId);
        Assert.Equal("chabi-user-42", wallet.OwnerId);
        var customer = await db.Set<Domain.Customers.VerifiedCustomer>().SingleAsync(c => c.Id == verified.CustomerId);
        Assert.Equal("chabi-user-42", customer.OwnerId);
        var opened = await db.Set<OutboxMessage>().SingleAsync(m => m.EventName == "wallet.opened.v1" && m.Key == wallet.Id.ToString());
        Assert.DoesNotContain("chabi-user-42", opened.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_second_verification_of_the_same_customer_keeps_one_wallet()
    {
        var customerId = Guid.NewGuid();

        await DispatchAsync("kyc.customers", "kyc.customer-verified.v1", new CustomerVerifiedIntegrationEvent(customerId));
        await DispatchAsync("kyc.customers", "kyc.customer-verified.v1", new CustomerVerifiedIntegrationEvent(customerId));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WalletDbContext>();
        Assert.Equal(1, await db.Set<WalletAccount>().CountAsync(w => w.CustomerId == customerId));
    }

    [Fact]
    public async Task Transfer_cleared_completes_the_transfer_once()
    {
        var transferId = await RequestTransferAsync();
        var cleared = new TransferClearedIntegrationEvent(Guid.NewGuid(), transferId);

        Assert.Equal(DispatchOutcome.Handled, await DispatchAsync("screening.results", "screening.transfer-cleared.v1", cleared));
        await DispatchAsync("screening.results", "screening.transfer-cleared.v1", cleared); // redelivery: skipped by the inbox
        // A late, contradicting result for the finished transfer changes nothing.
        await DispatchAsync("screening.results", "screening.transfer-flagged.v1",
            new TransferFlaggedIntegrationEvent(Guid.NewGuid(), transferId, "amount-over-limit"));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WalletDbContext>();
        var transfer = await db.Set<Transfer>().SingleAsync(t => t.Id == transferId);
        Assert.Equal(TransferStatus.Completed, transfer.Status);
        var recipient = await db.Set<WalletAccount>().SingleAsync(w => w.Id == transfer.ToWalletId);
        Assert.Equal(2_500, recipient.Balance.MinorUnits);
        Assert.Equal(1, await db.Set<OutboxMessage>().CountAsync(m =>
            m.EventName == "wallet.transfer-completed.v1" && m.Key == transfer.FromWalletId.ToString()));
        Assert.Equal(0, await db.Set<OutboxMessage>().CountAsync(m =>
            m.EventName == "wallet.transfer-rejected.v1" && m.Key == transfer.FromWalletId.ToString()));
    }

    [Fact]
    public async Task Transfer_flagged_rejects_the_transfer_and_releases_the_hold()
    {
        var transferId = await RequestTransferAsync();

        await DispatchAsync("screening.results", "screening.transfer-flagged.v1",
            new TransferFlaggedIntegrationEvent(Guid.NewGuid(), transferId, "recipient-flagged"));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WalletDbContext>();
        var transfer = await db.Set<Transfer>().SingleAsync(t => t.Id == transferId);
        Assert.Equal(TransferStatus.Rejected, transfer.Status);
        Assert.Equal("recipient-flagged", transfer.RejectionReason);
        var sender = await scope.ServiceProvider.GetRequiredService<IWalletRepository>().GetAsync(transfer.FromWalletId, CancellationToken.None);
        Assert.Equal(10_000, sender!.AvailableBalance.MinorUnits);
        var rejected = await db.Set<OutboxMessage>().SingleAsync(m =>
            m.EventName == "wallet.transfer-rejected.v1" && m.Key == transfer.FromWalletId.ToString());
        Assert.Contains("recipient-flagged", rejected.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Payout_succeeded_and_failed_settle_withdrawals()
    {
        var succeeded = await RequestWithdrawalAsync();
        var failed = await RequestWithdrawalAsync();

        await DispatchAsync("payout.results", "payout.succeeded.v1",
            new PayoutSucceededIntegrationEvent(Guid.NewGuid(), succeeded, 1, "bank-ref"));
        await DispatchAsync("payout.results", "payout.failed.v1",
            new PayoutFailedIntegrationEvent(Guid.NewGuid(), failed, 3, "attempts-exhausted"));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WalletDbContext>();
        var completed = await db.Set<Withdrawal>().SingleAsync(w => w.Id == succeeded);
        var compensated = await db.Set<Withdrawal>().SingleAsync(w => w.Id == failed);
        Assert.Equal(WithdrawalStatus.Completed, completed.Status);
        Assert.Equal(WithdrawalStatus.Failed, compensated.Status);
        Assert.Equal("attempts-exhausted", compensated.FailureReason);
        Assert.Equal(1, await db.Set<OutboxMessage>().CountAsync(m => m.EventName == "wallet.withdrawal-completed.v1" && m.Key == completed.WalletId.ToString()));
        Assert.Equal(1, await db.Set<OutboxMessage>().CountAsync(m => m.EventName == "wallet.withdrawal-failed.v1" && m.Key == compensated.WalletId.ToString()));
    }

    [Fact]
    public async Task A_second_verification_with_another_event_id_opens_nothing_and_publishes_nothing()
    {
        var customerId = Guid.NewGuid();

        Assert.Equal(DispatchOutcome.Handled,
            await DispatchAsync("kyc.customers", "kyc.customer-verified.v1", new CustomerVerifiedIntegrationEvent(customerId)));
        Assert.Equal(DispatchOutcome.Handled,
            await DispatchAsync("kyc.customers", "kyc.customer-verified.v1", new CustomerVerifiedIntegrationEvent(customerId)));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WalletDbContext>();
        var wallet = await db.Set<WalletAccount>().SingleAsync(w => w.CustomerId == customerId);
        Assert.Equal(1, await db.Set<OutboxMessage>().CountAsync(m => m.EventName == "wallet.opened.v1" && m.Key == wallet.Id.ToString()));
    }

    [Fact]
    public async Task Cleared_twice_under_two_event_ids_posts_the_transfer_once()
    {
        var transferId = await RequestTransferAsync();

        await DispatchAsync("screening.results", "screening.transfer-cleared.v1", new TransferClearedIntegrationEvent(Guid.NewGuid(), transferId));
        var version = await SenderVersionAsync(transferId);
        Assert.Equal(DispatchOutcome.Handled,
            await DispatchAsync("screening.results", "screening.transfer-cleared.v1", new TransferClearedIntegrationEvent(Guid.NewGuid(), transferId)));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WalletDbContext>();
        Assert.Equal(2, await db.Set<LedgerEntry>().CountAsync(e => e.PostingId == transferId));
        Assert.Equal(version, await SenderVersionAsync(transferId)); // wallets.version untouched: nothing changed
        var transfer = await db.Set<Transfer>().SingleAsync(t => t.Id == transferId);
        Assert.Equal(1, await db.Set<OutboxMessage>().CountAsync(m =>
            m.EventName == "wallet.transfer-completed.v1" && m.Key == transfer.FromWalletId.ToString()));
    }

    [Fact]
    public async Task A_flagged_transfer_ignores_a_late_clearance_and_releases_the_hold_once()
    {
        var transferId = await RequestTransferAsync();

        await DispatchAsync("screening.results", "screening.transfer-flagged.v1",
            new TransferFlaggedIntegrationEvent(Guid.NewGuid(), transferId, "sender-flagged"));
        await DispatchAsync("screening.results", "screening.transfer-flagged.v1",
            new TransferFlaggedIntegrationEvent(Guid.NewGuid(), transferId, "sender-flagged"));
        await DispatchAsync("screening.results", "screening.transfer-cleared.v1",
            new TransferClearedIntegrationEvent(Guid.NewGuid(), transferId));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WalletDbContext>();
        var transfer = await db.Set<Transfer>().SingleAsync(t => t.Id == transferId);
        Assert.Equal(TransferStatus.Rejected, transfer.Status);
        Assert.Equal(0, await db.Set<LedgerEntry>().CountAsync(e => e.PostingId == transferId));
        var recipient = await db.Set<WalletAccount>().SingleAsync(w => w.Id == transfer.ToWalletId);
        Assert.Equal(0, recipient.Balance.MinorUnits);
        var sender = await scope.ServiceProvider.GetRequiredService<IWalletRepository>().GetAsync(transfer.FromWalletId, CancellationToken.None);
        Assert.Equal(10_000, sender!.Balance.MinorUnits);
        Assert.Equal(10_000, sender.AvailableBalance.MinorUnits);
        Assert.Equal(1, await db.Set<OutboxMessage>().CountAsync(m =>
            m.EventName == "wallet.transfer-rejected.v1" && m.Key == transfer.FromWalletId.ToString()));
    }

    [Fact]
    public async Task A_settled_withdrawal_ignores_repeated_and_contradicting_payout_results()
    {
        var withdrawalId = await RequestWithdrawalAsync();

        await DispatchAsync("payout.results", "payout.succeeded.v1", new PayoutSucceededIntegrationEvent(Guid.NewGuid(), withdrawalId, 1, "bank-ref"));
        await DispatchAsync("payout.results", "payout.succeeded.v1", new PayoutSucceededIntegrationEvent(Guid.NewGuid(), withdrawalId, 1, "bank-ref"));
        await DispatchAsync("payout.results", "payout.failed.v1", new PayoutFailedIntegrationEvent(Guid.NewGuid(), withdrawalId, 2, "bank-error"));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WalletDbContext>();
        var withdrawal = await db.Set<Withdrawal>().SingleAsync(w => w.Id == withdrawalId);
        Assert.Equal(WithdrawalStatus.Completed, withdrawal.Status);
        Assert.Null(withdrawal.FailureReason);
        Assert.Equal(2, await db.Set<LedgerEntry>().CountAsync(e => e.PostingId == withdrawalId));
        var wallet = await db.Set<WalletAccount>().SingleAsync(w => w.Id == withdrawal.WalletId);
        Assert.Equal(6_000, wallet.Balance.MinorUnits);
        Assert.Equal(1, await db.Set<OutboxMessage>().CountAsync(m => m.EventName == "wallet.withdrawal-completed.v1" && m.Key == wallet.Id.ToString()));
        Assert.Equal(0, await db.Set<OutboxMessage>().CountAsync(m => m.EventName == "wallet.withdrawal-failed.v1" && m.Key == wallet.Id.ToString()));
    }

    [Fact]
    public async Task Requests_to_Screening_and_Payout_are_keyed_and_identified_by_the_transfer_and_withdrawal_id()
    {
        var transferId = await RequestTransferAsync();
        var withdrawalId = await RequestWithdrawalAsync();

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WalletDbContext>();
        var screening = await db.Set<OutboxMessage>().SingleAsync(m => m.Topic == "screening.requests" && m.Key == transferId.ToString());
        var payout = await db.Set<OutboxMessage>().SingleAsync(m => m.Topic == "payout.requests" && m.Key == withdrawalId.ToString());
        Assert.Contains($"\"transferId\":\"{transferId}\"", screening.Payload, StringComparison.Ordinal);
        Assert.Contains($"\"withdrawalId\":\"{withdrawalId}\"", payout.Payload, StringComparison.Ordinal);
        // The outbox row's id is the event id the relay publishes (header event-id) on every attempt.
        Assert.NotEqual(Guid.Empty, screening.Id);
        Assert.NotEqual(screening.Id, payout.Id);
    }

    private async Task<int> SenderVersionAsync(Guid transferId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WalletDbContext>();
        var transfer = await db.Set<Transfer>().AsNoTracking().SingleAsync(t => t.Id == transferId);
        return (await db.Set<WalletAccount>().AsNoTracking().SingleAsync(w => w.Id == transfer.FromWalletId)).Version;
    }

    [Fact]
    public async Task A_result_for_an_unknown_transfer_fails_so_it_is_retried_then_dead_lettered()
    {
        var unknown = new TransferClearedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid());

        var failure = await Assert.ThrowsAsync<ConsumerFailedException>(() =>
            DispatchAsync("screening.results", "screening.transfer-cleared.v1", unknown));

        Assert.Equal(Mehedi.Application.SharedKernel.Enums.ResultStatus.NotFound, failure.Status);
        await using var scope = factory.Services.CreateAsyncScope();
        var inbox = scope.ServiceProvider.GetRequiredService<WalletDbContext>().Set<InboxMessage>();
        Assert.False(await inbox.AnyAsync(m => m.EventId == unknown.EventId)); // rolled back with the handler
    }

    [Fact]
    public async Task Card_charge_approved_credits_the_wallet_once_and_publishes_topped_up()
    {
        var wallet = await SendAsync(new OpenWalletCommand(Guid.NewGuid(), DateTime.UtcNow));
        var topUpId = await RequestTopUpAsync(wallet.Value, 5_000);
        var approved = new CardChargeApprovedIntegrationEvent(topUpId, 5_000, "BDT", "card-ref-1");

        Assert.Equal(DispatchOutcome.Handled, await DispatchAsync("partners.card-charge-results", "partners.card-charge-approved.v1", approved));
        await DispatchAsync("partners.card-charge-results", "partners.card-charge-approved.v1", approved); // redelivery
        await DispatchAsync("partners.card-charge-results", "partners.card-charge-approved.v1",
            new CardChargeApprovedIntegrationEvent(topUpId, 5_000, "BDT", "card-ref-1")); // a repeat under a new event id
        await DispatchAsync("partners.card-charge-results", "partners.card-charge-declined.v1",
            new CardChargeDeclinedIntegrationEvent(topUpId, 5_000, "BDT", "card-declined")); // late and contradicting

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WalletDbContext>();
        var topUp = await db.Set<TopUp>().SingleAsync(t => t.Id == topUpId);
        Assert.Equal(TopUpStatus.Completed, topUp.Status);
        Assert.Equal("card-ref-1", topUp.CardReference);
        Assert.Equal(5_000, (await db.Set<WalletAccount>().SingleAsync(w => w.Id == wallet.Value)).Balance.MinorUnits);
        Assert.Equal(2, await db.Set<LedgerEntry>().CountAsync(e => e.PostingId == topUpId));
        Assert.Equal(1, await db.Set<OutboxMessage>().CountAsync(m => m.EventName == "wallet.topped-up.v1" && m.Key == wallet.Value.ToString()));
        Assert.False(await db.Set<OutboxMessage>().AnyAsync(m => m.EventName == "wallet.top-up-declined.v1" && m.Key == wallet.Value.ToString()));
    }

    [Fact]
    public async Task Card_charge_declined_declines_the_top_up_and_publishes_top_up_declined()
    {
        var wallet = await SendAsync(new OpenWalletCommand(Guid.NewGuid(), DateTime.UtcNow));
        var topUpId = await RequestTopUpAsync(wallet.Value, 5_000);

        Assert.Equal(DispatchOutcome.Handled, await DispatchAsync("partners.card-charge-results", "partners.card-charge-declined.v1",
            new CardChargeDeclinedIntegrationEvent(topUpId, 5_000, "BDT", "insufficient-funds")));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WalletDbContext>();
        var topUp = await db.Set<TopUp>().SingleAsync(t => t.Id == topUpId);
        Assert.Equal(TopUpStatus.Declined, topUp.Status);
        Assert.Equal("insufficient-funds", topUp.DeclineReason);
        Assert.Equal(0, (await db.Set<WalletAccount>().SingleAsync(w => w.Id == wallet.Value)).Balance.MinorUnits);
        var declined = await db.Set<OutboxMessage>().SingleAsync(m => m.EventName == "wallet.top-up-declined.v1" && m.Key == wallet.Value.ToString());
        Assert.Equal("wallet.events", declined.Topic);
        Assert.Contains($"\"topUpId\":\"{topUpId}\"", declined.Payload, StringComparison.Ordinal);
        Assert.Contains("\"reasonCode\":\"insufficient-funds\"", declined.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_approval_for_another_amount_fails_so_it_is_dead_lettered_and_credits_nothing()
    {
        var wallet = await SendAsync(new OpenWalletCommand(Guid.NewGuid(), DateTime.UtcNow));
        var topUpId = await RequestTopUpAsync(wallet.Value, 5_000);

        await Assert.ThrowsAsync<ConsumerFailedException>(() => DispatchAsync("partners.card-charge-results",
            "partners.card-charge-approved.v1", new CardChargeApprovedIntegrationEvent(topUpId, 9_000, "BDT", "card-ref")));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WalletDbContext>();
        Assert.Equal(TopUpStatus.Pending, (await db.Set<TopUp>().SingleAsync(t => t.Id == topUpId)).Status);
        Assert.Equal(0, (await db.Set<WalletAccount>().SingleAsync(w => w.Id == wallet.Value)).Balance.MinorUnits);
    }

    [Fact]
    public async Task The_timeout_sweep_rejects_a_transfer_left_in_screening_and_releases_the_hold()
    {
        var transferId = await RequestTransferAsync();
        var fresh = await RequestTransferAsync();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var longAgo = DateTime.UtcNow.AddMinutes(-11);
            await scope.ServiceProvider.GetRequiredService<WalletDbContext>().Set<Transfer>()
                .Where(t => t.Id == transferId)
                .ExecuteUpdateAsync(set => set.SetProperty(t => t.CreatedOn, longAgo));
        }

        var expired = await factory.Services.GetRequiredService<TransferTimeoutService>().SweepAsync(CancellationToken.None);

        Assert.True(expired >= 1);
        await using var read = factory.Services.CreateAsyncScope();
        var db = read.ServiceProvider.GetRequiredService<WalletDbContext>();
        var transfer = await db.Set<Transfer>().AsNoTracking().SingleAsync(t => t.Id == transferId);
        Assert.Equal(TransferStatus.Rejected, transfer.Status);
        Assert.Equal(Transfer.ScreeningTimeoutReason, transfer.RejectionReason);
        var sender = await read.ServiceProvider.GetRequiredService<IWalletRepository>().GetAsync(transfer.FromWalletId, CancellationToken.None);
        Assert.Equal(10_000, sender!.AvailableBalance.MinorUnits);
        Assert.Contains(await db.Set<OutboxMessage>().ToListAsync(), m =>
            m.EventName == "wallet.transfer-rejected.v1" && m.Payload.Contains("screening-timeout", StringComparison.Ordinal)
            && m.Payload.Contains(transferId.ToString(), StringComparison.Ordinal));
        Assert.Equal(TransferStatus.Screening, (await db.Set<Transfer>().AsNoTracking().SingleAsync(t => t.Id == fresh)).Status);
    }

    [Fact]
    public void In_testing_the_timeout_sweep_and_the_monitor_do_not_run()
    {
        var hosted = factory.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().ToList();

        Assert.DoesNotContain(hosted, service => service is TransferTimeoutService);
        Assert.DoesNotContain(hosted, service => service is Wallet.Infrastructure.Monitoring.PendingSagaMonitor);
    }

    private async Task<Guid> RequestTopUpAsync(Guid walletId, long amount)
    {
        var accepted = await SendAsync(new TopUpWalletCommand(walletId, amount, Guid.NewGuid().ToString()));
        return accepted.Value.Body!.TopUpId;
    }

    /// <summary>A top-up approved by the card gateway, as Wallet.Worker receives it.</summary>
    private async Task FundAsync(Guid walletId, long amount)
    {
        var topUpId = await RequestTopUpAsync(walletId, amount);
        Assert.Equal(DispatchOutcome.Handled, await DispatchAsync("partners.card-charge-results", "partners.card-charge-approved.v1",
            new CardChargeApprovedIntegrationEvent(topUpId, amount, "BDT", "seed")));
    }

    private async Task<Guid> RequestTransferAsync()
    {
        var sender = await SendAsync(new OpenWalletCommand(Guid.NewGuid(), DateTime.UtcNow));
        var recipient = await SendAsync(new OpenWalletCommand(Guid.NewGuid(), DateTime.UtcNow));
        await FundAsync(sender.Value, 10_000);
        var accepted = await SendAsync(new RequestTransferCommand(sender.Value, recipient.Value, 2_500, "transfer"));
        return accepted.Value.Body!.TransferId;
    }

    private async Task<Guid> RequestWithdrawalAsync()
    {
        var wallet = await SendAsync(new OpenWalletCommand(Guid.NewGuid(), DateTime.UtcNow));
        await FundAsync(wallet.Value, 10_000);
        var accepted = await SendAsync(new RequestWithdrawalCommand(wallet.Value, 4_000, "bank-ref", "withdraw"));
        return accepted.Value.Body!.WithdrawalId;
    }

    private async Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMediator>().Send(request);
    }

    private Task<DispatchOutcome> DispatchAsync(string topic, string eventName, IntegrationEvent @event)
    {
        var serializer = factory.Services.GetRequiredService<IEventSerializer>();
        var message = new IncomingMessage(
            topic,
            @event.EventId.ToString(),
            serializer.Serialize(@event, @event.GetType()),
            new Dictionary<string, string> { [EventHeaders.EventName] = eventName });
        return factory.Services.GetRequiredService<IMessageDispatcher>().DispatchAsync(message, "wallet", CancellationToken.None);
    }
}
