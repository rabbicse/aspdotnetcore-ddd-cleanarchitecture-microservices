using KYC.Domain.SeedWork;
using Mehedi.EventBus;

namespace KYC.Application.Abstractions;

/// <summary>An integration event ready for the outbox: where it goes and how it is partitioned.</summary>
/// <param name="Topic">The topic it is published to.</param>
/// <param name="Key">The partition key. Events with the same key are delivered in order.</param>
/// <param name="Event">The event itself.</param>
public sealed record OutgoingIntegrationEvent(string Topic, string Key, IntegrationEvent Event);

/// <summary>Decides which domain events other services get to hear about, and in what shape.</summary>
public interface IIntegrationEventMapper
{
    /// <summary>The integration event for <paramref name="domainEvent"/>, or <see langword="null"/> if it stays internal.</summary>
    OutgoingIntegrationEvent? Map(IDomainEvent domainEvent);
}
