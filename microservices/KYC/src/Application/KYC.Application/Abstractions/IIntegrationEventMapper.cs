using KYC.Domain.SeedWork;

namespace KYC.Application.Abstractions;

/// <summary>Decides which domain events other services get to hear about, and in what shape.</summary>
public interface IIntegrationEventMapper
{
    /// <summary>The integration event for <paramref name="domainEvent"/>, or <see langword="null"/> if it stays internal.</summary>
    IntegrationEvent? Map(IDomainEvent domainEvent);
}
