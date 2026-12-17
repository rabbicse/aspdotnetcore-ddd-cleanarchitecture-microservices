using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Mehedi.Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wallet.Application.IntegrationEvents.Consumed;
using Wallet.Application.UseCases.Transfers.Commands;
using Wallet.Application.UseCases.Wallets.Commands;
using Wallet.Application.UseCases.Withdrawals.Commands;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;
using Wallet.Domain.Withdrawals;
using Wallet.Infrastructure.Persistence;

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

    private async Task<Guid> RequestTransferAsync()
    {
        var sender = await SendAsync(new OpenWalletCommand(Guid.NewGuid(), DateTime.UtcNow));
        var recipient = await SendAsync(new OpenWalletCommand(Guid.NewGuid(), DateTime.UtcNow));
        await SendAsync(new TopUpWalletCommand(sender.Value, 10_000, "seed"));
        var accepted = await SendAsync(new RequestTransferCommand(sender.Value, recipient.Value, 2_500, "transfer"));
        return accepted.Value.Body!.TransferId;
    }

    private async Task<Guid> RequestWithdrawalAsync()
    {
        var wallet = await SendAsync(new OpenWalletCommand(Guid.NewGuid(), DateTime.UtcNow));
        await SendAsync(new TopUpWalletCommand(wallet.Value, 10_000, "seed"));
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
