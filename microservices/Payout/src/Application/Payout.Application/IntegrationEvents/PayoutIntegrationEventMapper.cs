using System.Globalization;
using Mehedi.Core.SharedKernel;
using Payout.Application.Abstractions;
using Payout.Domain.Payouts;

namespace Payout.Application.IntegrationEvents;

/// <summary>
/// Maps Payout's domain events to the integration events it publishes: the outcomes on <c>payout.results</c>, keyed by
/// the withdrawal id (a lower-case UUID string) so Wallet sees one withdrawal's results in order, and each attempt's
/// request to the bank on <c>partners.bank-payment-requests</c>, keyed by the payout id (the bank's idempotency key).
/// The payout request itself and the retries stay internal.
/// </summary>
/// <remarks>
/// Each outcome's event id is derived from the payout id (<see cref="StableEventId"/>), and its time is the domain
/// event's, so one payout's result is always the same event: a payout reaches one final state, at most once. A bank
/// request's id is derived from the payout id and the attempt, so each attempt is one event.
/// </remarks>
public sealed class PayoutIntegrationEventMapper : IIntegrationEventMapper
{
    private const string SucceededName = "payout.succeeded.v1";
    private const string FailedName = "payout.failed.v1";
    private const string BankPaymentRequestedName = "payout.bank-payment-requested.v1";

    public OutgoingIntegrationEvent? Map(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        return domainEvent switch
        {
            PayoutSucceededDomainEvent e => Results(e.WithdrawalId,
                new PayoutSucceededIntegrationEvent(e.PayoutId, e.WithdrawalId, e.Attempts, e.BankReference)
                {
                    EventId = StableEventId.For(SucceededName, e.PayoutId),
                    OccurredOnUtc = e.OccurredOn,
                }),
            PayoutFailedDomainEvent e => Results(e.WithdrawalId,
                new PayoutFailedIntegrationEvent(e.PayoutId, e.WithdrawalId, e.Attempts, e.ReasonCode)
                {
                    EventId = StableEventId.For(FailedName, e.PayoutId),
                    OccurredOnUtc = e.OccurredOn,
                }),
            PayoutBankPaymentRequestedDomainEvent e => new OutgoingIntegrationEvent(
                PayoutTopics.BankPaymentRequests,
                e.PayoutId.ToString("D", CultureInfo.InvariantCulture),
                new BankPaymentRequestedIntegrationEvent(e.PayoutId, e.Attempt, e.Amount, e.Currency, e.BeneficiaryRef)
                {
                    EventId = StableEventId.For(
                        BankPaymentRequestedName,
                        string.Create(CultureInfo.InvariantCulture, $"{e.PayoutId:D}:{e.Attempt}")),
                    OccurredOnUtc = e.OccurredOn,
                }),
            _ => null,
        };
    }

    private static OutgoingIntegrationEvent Results(Guid withdrawalId, Mehedi.EventBus.IntegrationEvent @event) =>
        new(PayoutTopics.Results, withdrawalId.ToString("D", CultureInfo.InvariantCulture), @event);
}
