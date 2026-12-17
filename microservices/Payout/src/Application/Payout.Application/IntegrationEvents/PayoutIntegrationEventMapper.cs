using System.Globalization;
using Mehedi.Core.SharedKernel;
using Payout.Application.Abstractions;
using Payout.Domain.Payouts;

namespace Payout.Application.IntegrationEvents;

/// <summary>
/// Maps Payout's domain events to the integration events it publishes on <c>payout.results</c>, keyed by the
/// withdrawal id (a lower-case UUID string) so Wallet sees one withdrawal's results in order. Only the outcomes leave
/// the service; requests and retries stay internal.
/// </summary>
/// <remarks>
/// Each outcome's event id is derived from the payout id (<see cref="StableEventId"/>), and its time is the domain
/// event's, so one payout's result is always the same event: a payout reaches one final state, at most once.
/// </remarks>
public sealed class PayoutIntegrationEventMapper : IIntegrationEventMapper
{
    private const string SucceededName = "payout.succeeded.v1";
    private const string FailedName = "payout.failed.v1";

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
            _ => null,
        };
    }

    private static OutgoingIntegrationEvent Results(Guid withdrawalId, Mehedi.EventBus.IntegrationEvent @event) =>
        new(PayoutTopics.Results, withdrawalId.ToString("D", CultureInfo.InvariantCulture), @event);
}
