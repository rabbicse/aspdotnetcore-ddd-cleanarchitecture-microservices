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
public sealed class PayoutIntegrationEventMapper : IIntegrationEventMapper
{
    public OutgoingIntegrationEvent? Map(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        return domainEvent switch
        {
            PayoutSucceededDomainEvent e => Results(e.WithdrawalId,
                new PayoutSucceededIntegrationEvent(e.PayoutId, e.WithdrawalId, e.Attempts, e.BankReference)),
            PayoutFailedDomainEvent e => Results(e.WithdrawalId,
                new PayoutFailedIntegrationEvent(e.PayoutId, e.WithdrawalId, e.Attempts, e.ReasonCode)),
            _ => null,
        };
    }

    private static OutgoingIntegrationEvent Results(Guid withdrawalId, Mehedi.EventBus.IntegrationEvent @event) =>
        new(PayoutTopics.Results, withdrawalId.ToString("D", CultureInfo.InvariantCulture), @event);
}
