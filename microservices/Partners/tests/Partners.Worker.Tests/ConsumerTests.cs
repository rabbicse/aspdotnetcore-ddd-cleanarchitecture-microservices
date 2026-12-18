using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Partners.Application.IntegrationEvents.Consumed;
using Partners.Domain.BankPayments;
using Partners.Domain.CardCharges;
using Partners.Infrastructure.Persistence;

namespace Partners.Worker.Tests;

/// <summary>The requests through the real dispatcher and inbox (SQLite), as Partners.Worker handles them.</summary>
public class ConsumerTests(PartnersWorkerFactory factory) : IClassFixture<PartnersWorkerFactory>
{
    [Fact]
    public async Task A_card_charge_request_is_approved_and_its_answer_staged()
    {
        var requested = new CardChargeRequestedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), 40_000, "BDT");

        Assert.Equal(DispatchOutcome.Handled,
            await DispatchAsync("partners.card-charge-requests", "wallet.card-charge-requested.v1", requested));

        using var scope = factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<PartnersDbContext>();
        var charge = await dbContext.CardCharges.AsNoTracking().SingleAsync(c => c.Id == requested.TopUpId);
        Assert.Equal(CardChargeOutcome.Approved, charge.Outcome);
        var message = Assert.Single(await dbContext.Set<OutboxMessage>().AsNoTracking()
            .Where(m => m.Key == requested.TopUpId.ToString()).ToListAsync());
        Assert.Equal(("partners.card-charge-results", "partners.card-charge-approved.v1"), (message.Topic, message.EventName));
    }

    [Fact]
    public async Task A_bank_payment_request_is_paid_and_its_answer_staged()
    {
        var requested = new BankPaymentRequestedIntegrationEvent(Guid.NewGuid(), 1, 7_500, "BDT", "OK-worker");

        Assert.Equal(DispatchOutcome.Handled,
            await DispatchAsync("partners.bank-payment-requests", "payout.bank-payment-requested.v1", requested));

        using var scope = factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<PartnersDbContext>();
        var payment = await dbContext.BankPayments.AsNoTracking().SingleAsync(p => p.Id == requested.PayoutId);
        Assert.Equal(BankPaymentOutcome.Accepted, payment.Outcome);
        var message = Assert.Single(await dbContext.Set<OutboxMessage>().AsNoTracking()
            .Where(m => m.Key == requested.PayoutId.ToString()).ToListAsync());
        Assert.Equal(("partners.bank-payment-results", "partners.bank-payment-accepted.v1"), (message.Topic, message.EventName));
    }

    [Fact]
    public void Testing_runs_no_relay_and_no_consumer()
    {
        var hosted = factory.Services.GetServices<IHostedService>().Select(service => service.GetType().Name).ToList();

        // The relay is always hosted and idles while Messaging:Outbox:RelayEnabled is false (true in appsettings.json).
        Assert.False(factory.Services.GetRequiredService<IOptions<OutboxOptions>>().Value.RelayEnabled);
        Assert.DoesNotContain(hosted, name => name.Contains("Consumer", StringComparison.OrdinalIgnoreCase));
    }

    private Task<DispatchOutcome> DispatchAsync(string topic, string eventName, IntegrationEvent @event)
    {
        var serializer = factory.Services.GetRequiredService<IEventSerializer>();
        var message = new IncomingMessage(
            topic,
            @event.EventId.ToString(),
            serializer.Serialize(@event, @event.GetType()),
            new Dictionary<string, string> { [EventHeaders.EventName] = eventName });
        return factory.Services.GetRequiredService<IMessageDispatcher>().DispatchAsync(message, "partners", CancellationToken.None);
    }
}
