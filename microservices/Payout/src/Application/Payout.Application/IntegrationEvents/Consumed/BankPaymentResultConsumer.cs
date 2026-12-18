using Mehedi.EventBus;
using Mehedi.Mediator;
using Payout.Application.Abstractions.Bank;
using Payout.Application.UseCases.Payouts.Answers;

namespace Payout.Application.IntegrationEvents.Consumed;

/// <summary>
/// The bank's answers on <c>partners.bank-payment-results</c>: each is recorded on its payout
/// (<see cref="RecordBankAnswerCommand"/>). Payout.Worker runs it behind the inbox, so the payout's change, its outcome
/// event in the outbox and the inbox row commit together. A stale or repeated answer changes nothing.
/// </summary>
public sealed class BankPaymentResultConsumer(ISender sender) :
    IIntegrationEventHandler<BankPaymentAcceptedIntegrationEvent>,
    IIntegrationEventHandler<BankPaymentDeclinedIntegrationEvent>,
    IIntegrationEventHandler<BankPaymentUnavailableIntegrationEvent>
{
    public Task HandleAsync(BankPaymentAcceptedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        return sender.Send(
            new RecordBankAnswerCommand(@event.PayoutId, @event.Attempt, BankOutcome.Accepted, @event.BankReference),
            cancellationToken);
    }

    public Task HandleAsync(BankPaymentDeclinedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        return sender.Send(
            new RecordBankAnswerCommand(@event.PayoutId, @event.Attempt, BankOutcome.Declined, @event.Code),
            cancellationToken);
    }

    public Task HandleAsync(BankPaymentUnavailableIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        return sender.Send(
            new RecordBankAnswerCommand(@event.PayoutId, @event.Attempt, BankOutcome.Unavailable, @event.Code),
            cancellationToken);
    }
}
