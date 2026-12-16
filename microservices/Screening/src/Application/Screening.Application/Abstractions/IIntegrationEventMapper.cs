using Mehedi.Core.SharedKernel;
using Mehedi.EventBus;

namespace Screening.Application.Abstractions;

/// <summary>An integration event ready for the outbox: where it goes and how it is partitioned.</summary>
/// <param name="Topic">The topic it is published to.</param>
/// <param name="Key">The partition key (the aggregate's id). Events with the same key are delivered in order.</param>
/// <param name="Event">The event itself.</param>
public sealed record OutgoingIntegrationEvent(string Topic, string Key, IntegrationEvent Event);

/// <summary>
/// Decides which domain events other services get to hear about, and in what shape (docs/events.md). The unit of work
/// stages what it returns in the outbox, in the same transaction as the change.
/// </summary>
public interface IIntegrationEventMapper
{
    /// <summary>The integration event for <paramref name="domainEvent"/>, or <see langword="null"/> if it stays internal.</summary>
    OutgoingIntegrationEvent? Map(IDomainEvent domainEvent);
}
