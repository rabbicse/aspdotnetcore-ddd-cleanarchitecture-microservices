using Mehedi.EventBus;
using Mehedi.Mediator;
using Partners.Application.UseCases.BankPayments;
using Partners.Application.UseCases.CardCharges;

namespace Partners.Application.IntegrationEvents.Consumed;

// Partners.Worker's consumers. Each runs behind the idempotent inbox, so the fake partner's memory, the answer in the
// outbox and the inbox row commit in one transaction; a redelivered request is skipped. A request that fails (a bad
// amount, say) throws: the transport retries with backoff, then dead-letters it to partners.dlq.

/// <summary>A card charge request: the fake card gateway answers on <c>partners.card-charge-results</c>.</summary>
public sealed class CardChargeRequestedConsumer(ISender sender) : IIntegrationEventHandler<CardChargeRequestedIntegrationEvent>
{
    public async Task HandleAsync(CardChargeRequestedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        await sender.Send(new ChargeCardCommand(@event.TopUpId, @event.WalletId, @event.Amount, @event.Currency), cancellationToken)
            .ConfigureAwait(false);
    }
}

/// <summary>A bank payment request: the fake bank answers on <c>partners.bank-payment-results</c> (or loses the answer).</summary>
public sealed class BankPaymentRequestedConsumer(ISender sender) : IIntegrationEventHandler<BankPaymentRequestedIntegrationEvent>
{
    public async Task HandleAsync(BankPaymentRequestedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        await sender.Send(
            new PayToBankCommand(@event.PayoutId, @event.Attempt, @event.Amount, @event.Currency, @event.BeneficiaryRef),
            cancellationToken).ConfigureAwait(false);
    }
}
