using System.Globalization;
using Mehedi.Core.SharedKernel;
using Mehedi.EventBus;
using Partners.Application.Abstractions;
using Partners.Domain.BankPayments;
using Partners.Domain.CardCharges;

namespace Partners.Application.IntegrationEvents;

/// <summary>
/// Maps the fakes' answers to the integration events Partners publishes: card answers on
/// <c>partners.card-charge-results</c> keyed by top-up id, bank answers on <c>partners.bank-payment-results</c> keyed
/// by payout id (lower-case UUID strings).
/// </summary>
/// <remarks>
/// Stored answers get a stable event id (<see cref="StableEventId"/>: the event name and the key), so re-sending one
/// for a repeated request publishes the same event. A 503 is stable per attempt (the payout id and the attempt). A
/// refused mismatch is not stored and gets a new id. The time is the domain event's: when the answer was decided.
/// </remarks>
public sealed class PartnersIntegrationEventMapper : IIntegrationEventMapper
{
    public OutgoingIntegrationEvent? Map(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        return domainEvent switch
        {
            CardChargeApprovedDomainEvent e => Card(e.TopUpId,
                new CardChargeApprovedIntegrationEvent(e.TopUpId, e.Amount, e.Currency, e.Reference)
                {
                    EventId = StableEventId.For(Names.CardChargeApproved, e.TopUpId),
                    OccurredOnUtc = e.OccurredOn,
                }),
            CardChargeDeclinedDomainEvent e => Card(e.TopUpId,
                new CardChargeDeclinedIntegrationEvent(e.TopUpId, e.Amount, e.Currency, e.ReasonCode)
                {
                    EventId = e.Stored ? StableEventId.For(Names.CardChargeDeclined, e.TopUpId) : Guid.CreateVersion7(),
                    OccurredOnUtc = e.OccurredOn,
                }),
            BankPaymentAcceptedDomainEvent e => Bank(e.PayoutId,
                new BankPaymentAcceptedIntegrationEvent(e.PayoutId, e.Attempt, e.BankReference)
                {
                    EventId = StableEventId.For(Names.BankPaymentAccepted, e.PayoutId),
                    OccurredOnUtc = e.OccurredOn,
                }),
            BankPaymentDeclinedDomainEvent e => Bank(e.PayoutId,
                new BankPaymentDeclinedIntegrationEvent(e.PayoutId, e.Attempt, e.Code)
                {
                    EventId = e.Stored ? StableEventId.For(Names.BankPaymentDeclined, e.PayoutId) : Guid.CreateVersion7(),
                    OccurredOnUtc = e.OccurredOn,
                }),
            BankPaymentUnavailableDomainEvent e => Bank(e.PayoutId,
                new BankPaymentUnavailableIntegrationEvent(e.PayoutId, e.Attempt, e.Code)
                {
                    EventId = StableEventId.For(Names.BankPaymentUnavailable, AttemptSubject(e.PayoutId, e.Attempt)),
                    OccurredOnUtc = e.OccurredOn,
                }),
            _ => null,
        };
    }

    /// <summary>The subject of a per-attempt event id: <c>{payoutId:D}:{attempt}</c>.</summary>
    public static string AttemptSubject(Guid payoutId, int attempt) =>
        string.Create(CultureInfo.InvariantCulture, $"{payoutId:D}:{attempt}");

    private static OutgoingIntegrationEvent Card(Guid topUpId, IntegrationEvent @event) =>
        new(PartnersTopics.CardChargeResults, topUpId.ToString("D", CultureInfo.InvariantCulture), @event);

    private static OutgoingIntegrationEvent Bank(Guid payoutId, IntegrationEvent @event) =>
        new(PartnersTopics.BankPaymentResults, payoutId.ToString("D", CultureInfo.InvariantCulture), @event);
}
