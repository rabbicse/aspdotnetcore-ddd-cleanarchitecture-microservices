using Mehedi.Core.SharedKernel;
using Payout.Application.Abstractions;

namespace Payout.Application.IntegrationEvents;

/// <summary>Maps Payout's domain events to the integration events it publishes (see KYC's CustomerIntegrationEventMapper).</summary>
public sealed class PayoutIntegrationEventMapper : IIntegrationEventMapper
{
    public OutgoingIntegrationEvent? Map(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        // TODO(payout): map the domain events once the aggregates exist, for example
        //   PayoutSucceededDomainEvent e => new OutgoingIntegrationEvent(PayoutTopics.Results, e.WithdrawalId.ToString(),
        //       new PayoutSucceededIntegrationEvent(e.PayoutId, e.WithdrawalId, e.Attempts, e.BankReference)),
        //   keyed by withdrawalId (a lower-case UUID string).
        return null;
    }
}
