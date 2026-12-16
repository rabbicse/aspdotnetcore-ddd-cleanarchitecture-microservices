using Mehedi.Core.SharedKernel;
using Wallet.Application.Abstractions;

namespace Wallet.Application.IntegrationEvents;

/// <summary>Maps Wallet's domain events to the integration events it publishes (see KYC's CustomerIntegrationEventMapper).</summary>
public sealed class WalletIntegrationEventMapper : IIntegrationEventMapper
{
    public OutgoingIntegrationEvent? Map(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        // TODO(wallet): map the domain events once the aggregates exist, for example
        //   WalletOpenedDomainEvent e => new OutgoingIntegrationEvent(WalletTopics.WalletEvents, e.WalletId.ToString(),
        //       new WalletOpenedIntegrationEvent(e.WalletId, e.CustomerId, e.Currency)),
        //   and likewise to screening.requests (key transferId) and payout.requests (key withdrawalId).
        //   Keys are lower-case UUID strings (Guid.ToString()).
        return null;
    }
}
