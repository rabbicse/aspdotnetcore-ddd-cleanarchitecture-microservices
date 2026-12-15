using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.Enums;
using KYC.Domain.SeedWork;

namespace KYC.Analytics.ClickHouse.Infrastructure.Feed;

/// <summary>Maps customer domain events onto fact-table rows, dropping every piece of personal data.</summary>
public static class KycEventRowMapper
{
    /// <summary>The row for <paramref name="domainEvent"/>, or <c>null</c> for an event analytics does not record.</summary>
    /// <remarks>
    /// Verified and rejected events carry only the change, so their rows have no country or age band. The queries
    /// take those attributes from the customer's <c>Created</c> row (the registration), so nothing is lost.
    /// </remarks>
    public static KycEventRow? ToRow(IDomainEvent domainEvent) => domainEvent switch
    {
        CustomerCreatedDomainEvent created => FromState(created, KycEventTypes.Created),
        CustomerUpdatedDomainEvent updated => FromState(updated, KycEventTypes.Updated),
        CustomerDeletedDomainEvent deleted => FromState(deleted, KycEventTypes.Deleted),
        CustomerVerifiedDomainEvent verified => Bare(verified, KycEventTypes.Verified, KYCStatus.Verified),
        CustomerRejectedDomainEvent rejected => Bare(rejected, KycEventTypes.Rejected, KYCStatus.Rejected),
        _ => null,
    };

    private static KycEventRow FromState(CustomerBaseDomainEvent domainEvent, string eventType)
    {
        var occurredOn = ToUtc(domainEvent.OccurredOn);
        return new KycEventRow(
            domainEvent.EventId,
            domainEvent.AggregateId,
            eventType,
            domainEvent.Status.ToString(),
            domainEvent.Address?.Country ?? string.Empty,
            AgeBand.Of(domainEvent.Dob, DateOnly.FromDateTime(occurredOn)),
            occurredOn);
    }

    private static KycEventRow Bare(IDomainEvent domainEvent, string eventType, KYCStatus status) => new(
        domainEvent.EventId,
        domainEvent.AggregateId,
        eventType,
        status.ToString(),
        string.Empty,
        string.Empty,
        ToUtc(domainEvent.OccurredOn));

    private static DateTime ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };
}
