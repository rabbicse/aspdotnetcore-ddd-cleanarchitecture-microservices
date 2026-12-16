using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Payout.Application.Abstractions.Bank;
using Payout.Application.IntegrationEvents.Consumed;
using Payout.Application.UseCases.Payouts.Processing;
using Payout.Domain.Payouts;
using Payout.Infrastructure.Bank;
using Payout.Infrastructure.Persistence;
using Payout.Infrastructure.Processing;

namespace Payout.Worker.Tests;

/// <summary><c>wallet.payout-requested.v1</c> through the real dispatcher and inbox (SQLite), then the processor.</summary>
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
    public async Task The_processor_pays_a_consumed_request_and_stages_the_result_in_the_outbox()
    {
        var requested = new PayoutRequestedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), 5_000, "BDT", "OK-e2e");
        await DispatchAsync(requested);
        var processor = factory.Services.GetRequiredService<PayoutProcessor>();

        // Other tests' payouts may be due as well; go round until this one is done.
        for (var round = 0; round < 5 && !await IsFinalAsync(requested.WithdrawalId); round++)
        {
            await processor.ProcessDueAsync(CancellationToken.None);
        }

        using var scope = factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<PayoutDbContext>();
        var payout = await dbContext.Payouts.AsNoTracking().SingleAsync(p => p.WithdrawalId == requested.WithdrawalId);
        Assert.Equal(PayoutStatus.Succeeded, payout.Status);
        var message = Assert.Single(await dbContext.Set<OutboxMessage>().AsNoTracking()
            .Where(m => m.Key == requested.WithdrawalId.ToString()).ToListAsync());
        Assert.Equal(("payout.results", "payout.succeeded.v1"), (message.Topic, message.EventName));
    }

    [Fact]
    public void The_worker_pays_through_the_fake_bank_and_runs_no_processor_in_Testing()
    {
        Assert.IsType<FakeBank>(factory.Services.GetRequiredService<IBankClient>());
        Assert.NotNull(factory.Services.GetRequiredService<PayoutProcessor>());
        Assert.DoesNotContain(factory.Services.GetServices<IHostedService>(), service => service is PayoutProcessor);
        using var scope = factory.Services.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<PayoutAttemptRunner>());
    }

    private async Task<bool> IsFinalAsync(Guid withdrawalId)
    {
        using var scope = factory.Services.CreateScope();
        var payout = await scope.ServiceProvider.GetRequiredService<PayoutDbContext>().Payouts.AsNoTracking()
            .SingleAsync(p => p.WithdrawalId == withdrawalId);
        return payout.Status != PayoutStatus.Pending;
    }

    private Task<DispatchOutcome> DispatchAsync(IntegrationEvent @event)
    {
        var serializer = factory.Services.GetRequiredService<IEventSerializer>();
        var message = new IncomingMessage(
            "payout.requests",
            @event.EventId.ToString(),
            serializer.Serialize(@event, @event.GetType()),
            new Dictionary<string, string> { [EventHeaders.EventName] = "wallet.payout-requested.v1" });
        return factory.Services.GetRequiredService<IMessageDispatcher>().DispatchAsync(message, "payout", CancellationToken.None);
    }
}
