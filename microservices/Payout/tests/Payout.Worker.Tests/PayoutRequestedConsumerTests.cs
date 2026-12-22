using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Payout.Application.IntegrationEvents.Consumed;
using Payout.Application.UseCases.Payouts.Processing;
using Payout.Domain.Payouts;
using Payout.Infrastructure.Persistence;
using Payout.Infrastructure.Processing;

namespace Payout.Worker.Tests;

/// <summary>
/// <c>wallet.payout-requested.v1</c> and the bank's answers (<c>partners.bank-payment-results</c>) through the real
/// dispatcher and inbox (SQLite), and the processor in between.
/// </summary>
public class PayoutRequestedConsumerTests(PayoutWorkerFactory factory) : IClassFixture<PayoutWorkerFactory>
{
    [Fact]
    public async Task A_payout_request_records_a_pending_payout_due_at_once()
    {
        var requested = new PayoutRequestedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), 75_000, "BDT", "OK-consumer-1");

        Assert.Equal(DispatchOutcome.Handled, await DispatchAsync(requested));

        using var scope = factory.Services.CreateScope();
        var payout = await scope.ServiceProvider.GetRequiredService<PayoutDbContext>().Payouts.AsNoTracking()
            .SingleAsync(p => p.WithdrawalId == requested.WithdrawalId);
        Assert.Equal((PayoutStatus.Pending, 0, 75_000L, "BDT", requested.WalletId),
            (payout.Status, payout.Attempts, payout.Amount, payout.Currency, payout.WalletId));
        Assert.NotNull(payout.NextAttemptAt);
    }

    [Fact]
    public async Task An_invalid_payout_request_is_handled_as_a_failed_payout_not_dead_lettered()
    {
        // Wallet's saga waits for an outcome: a request that can never be paid must answer payout.failed.v1.
        var requested = new PayoutRequestedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), -1, "BDT", "OK-invalid");

        Assert.Equal(DispatchOutcome.Handled, await DispatchAsync(requested));

        var payout = await PayoutAsync(requested.WithdrawalId);
        Assert.Equal((PayoutStatus.Failed, PayoutFailureReasons.InvalidRequest, PayoutErrorCodes.InvalidAmount),
            (payout.Status, payout.FailureReason, payout.LastError));
        using var scope = factory.Services.CreateScope();
        var message = Assert.Single(await scope.ServiceProvider.GetRequiredService<PayoutDbContext>().Set<OutboxMessage>()
            .AsNoTracking().Where(m => m.Key == requested.WithdrawalId.ToString()).ToListAsync());
        Assert.Equal(("payout.results", "payout.failed.v1"), (message.Topic, message.EventName));
    }

    [Fact]
    public async Task A_second_request_for_the_same_withdrawal_is_ignored()
    {
        var withdrawalId = Guid.NewGuid();
        var first = new PayoutRequestedIntegrationEvent(withdrawalId, Guid.NewGuid(), 10_000, "BDT", "OK-dup");
        var second = new PayoutRequestedIntegrationEvent(withdrawalId, Guid.NewGuid(), 99_999, "BDT", "OK-dup"); // new event id

        Assert.Equal(DispatchOutcome.Handled, await DispatchAsync(first));
        Assert.Equal(DispatchOutcome.Handled, await DispatchAsync(second));

        using var scope = factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<PayoutDbContext>();
        var payout = Assert.Single(await dbContext.Payouts.AsNoTracking().Where(p => p.WithdrawalId == withdrawalId).ToListAsync());
        Assert.Equal(10_000, payout.Amount); // the first request stands
        var handled = await dbContext.Set<InboxMessage>().AsNoTracking()
            .Where(m => m.EventId == first.EventId || m.EventId == second.EventId).CountAsync();
        Assert.Equal(2, handled);
    }

    [Fact]
    public async Task The_processor_asks_the_bank_and_the_banks_answer_settles_the_payout_through_the_outbox()
    {
        var requested = new PayoutRequestedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), 5_000, "BDT", "OK-e2e");
        await DispatchAsync(requested);
        var processor = factory.Services.GetRequiredService<PayoutProcessor>();

        // Other tests' payouts may be due as well; go round until this one's request is out.
        for (var round = 0; round < 5 && await PayoutAsync(requested.WithdrawalId) is { Attempts: 0 }; round++)
        {
            await processor.ProcessDueAsync(CancellationToken.None);
        }

        var payout = await PayoutAsync(requested.WithdrawalId);
        using (var scope = factory.Services.CreateScope())
        {
            var request = Assert.Single(await scope.ServiceProvider.GetRequiredService<PayoutDbContext>().Set<OutboxMessage>()
                .AsNoTracking().Where(m => m.Key == payout.Id.ToString()).ToListAsync());
            Assert.Equal(("partners.bank-payment-requests", "payout.bank-payment-requested.v1"), (request.Topic, request.EventName));
        }

        var accepted = new BankPaymentAcceptedIntegrationEvent(payout.Id, 1, "FB-WORKER-1");
        Assert.Equal(DispatchOutcome.Handled, await DispatchAsync(accepted, "partners.bank-payment-results", "partners.bank-payment-accepted.v1"));
        Assert.Equal(DispatchOutcome.Handled, await DispatchAsync(accepted, "partners.bank-payment-results", "partners.bank-payment-accepted.v1")); // redelivery

        payout = await PayoutAsync(requested.WithdrawalId);
        Assert.Equal((PayoutStatus.Succeeded, "FB-WORKER-1"), (payout.Status, payout.BankReference));
        using (var scope = factory.Services.CreateScope())
        {
            var message = Assert.Single(await scope.ServiceProvider.GetRequiredService<PayoutDbContext>().Set<OutboxMessage>()
                .AsNoTracking().Where(m => m.Key == requested.WithdrawalId.ToString()).ToListAsync());
            Assert.Equal(("payout.results", "payout.succeeded.v1"), (message.Topic, message.EventName));
        }
    }

    [Fact]
    public async Task A_decline_from_the_bank_fails_the_payout()
    {
        var requested = new PayoutRequestedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), 5_000, "BDT", "FAIL-e2e");
        await DispatchAsync(requested);
        var processor = factory.Services.GetRequiredService<PayoutProcessor>();
        for (var round = 0; round < 5 && await PayoutAsync(requested.WithdrawalId) is { Attempts: 0 }; round++)
        {
            await processor.ProcessDueAsync(CancellationToken.None);
        }

        var payout = await PayoutAsync(requested.WithdrawalId);
        Assert.Equal(DispatchOutcome.Handled, await DispatchAsync(
            new BankPaymentDeclinedIntegrationEvent(payout.Id, 1, "account-closed"),
            "partners.bank-payment-results", "partners.bank-payment-declined.v1"));

        payout = await PayoutAsync(requested.WithdrawalId);
        Assert.Equal((PayoutStatus.Failed, "bank-declined", "account-closed"), (payout.Status, payout.FailureReason, payout.LastError));
    }

    [Fact]
    public void The_worker_runs_no_processor_in_Testing()
    {
        Assert.NotNull(factory.Services.GetRequiredService<PayoutProcessor>());
        Assert.DoesNotContain(factory.Services.GetServices<IHostedService>(), service => service is PayoutProcessor);
        using var scope = factory.Services.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<PayoutAttemptRunner>());
    }

    private async Task<Domain.Payouts.Payout> PayoutAsync(Guid withdrawalId)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<PayoutDbContext>().Payouts.AsNoTracking()
            .SingleAsync(p => p.WithdrawalId == withdrawalId);
    }

    private Task<DispatchOutcome> DispatchAsync(
        IntegrationEvent @event, string topic = "payout.requests", string eventName = "wallet.payout-requested.v1")
    {
        var serializer = factory.Services.GetRequiredService<IEventSerializer>();
        var message = new IncomingMessage(
            topic,
            @event.EventId.ToString(),
            serializer.Serialize(@event, @event.GetType()),
            new Dictionary<string, string> { [EventHeaders.EventName] = eventName });
        return factory.Services.GetRequiredService<IMessageDispatcher>().DispatchAsync(message, "payout", CancellationToken.None);
    }
}
