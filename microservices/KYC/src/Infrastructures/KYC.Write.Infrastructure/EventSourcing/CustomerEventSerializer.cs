using System.Text.Json;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.Enums;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;

namespace KYC.Write.Infrastructure.EventSourcing;

/// <summary>
/// Turns the customer's domain events into stored events and back. The event type is the domain event's name
/// (<see cref="IDomainEvent.MessageType"/>), the data JSON with the property names the old side log wrote (PascalCase,
/// enums as numbers), so its streams stay readable; properties added since (the owner in the registration) are simply
/// missing from old events. The stored event id is the domain event's id.
/// </summary>
public sealed class CustomerEventSerializer
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    /// <summary>The event types of a customer stream.</summary>
    public static readonly IReadOnlySet<string> EventTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(CustomerCreatedDomainEvent),
        nameof(CustomerUpdatedDomainEvent),
        nameof(CustomerVerifiedDomainEvent),
        nameof(CustomerRejectedDomainEvent),
        nameof(CustomerDeletedDomainEvent),
        nameof(CustomerDocumentUploadRequestedDomainEvent),
        nameof(CustomerDocumentUploadedDomainEvent),
        nameof(CustomerImportedDomainEvent),
    };

#pragma warning disable CA1822 // An instance, so it can be injected and replaced.
    public EventToAppend Serialize(IDomainEvent domainEvent, EventMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        ArgumentNullException.ThrowIfNull(metadata);

        object data = domainEvent switch
        {
            CustomerCreatedDomainEvent e => new DetailsData(e.Id, e.FirstName, e.LastName, e.Dob, AddressData.From(e.Address), (int)e.Status, e.OccurredOn, e.OwnerId),
            CustomerUpdatedDomainEvent e => new DetailsData(e.Id, e.FirstName, e.LastName, e.Dob, AddressData.From(e.Address), (int)e.Status, e.OccurredOn, null),
            CustomerDeletedDomainEvent e => new DetailsData(e.Id, e.FirstName, e.LastName, e.Dob, AddressData.From(e.Address), (int)e.Status, e.OccurredOn, null),
            CustomerVerifiedDomainEvent e => new VerifiedData(e.Id, e.OccurredOn, e.OwnerId),
            CustomerRejectedDomainEvent e => new RejectedData(e.Id, e.Reason, e.OccurredOn),
            CustomerDocumentUploadRequestedDomainEvent e => new DocumentRequestedData(e.Id, e.DocumentId, (int)e.Kind, e.ContentType, e.Size, e.OccurredOn),
            CustomerDocumentUploadedDomainEvent e => new DocumentUploadedData(e.Id, e.DocumentId, (int)e.Kind, e.OccurredOn),
            CustomerImportedDomainEvent e => ImportedData.From(e),
            _ => throw new ArgumentException($"{domainEvent.MessageType} is not a customer event.", nameof(domainEvent)),
        };

        return new EventToAppend(
            domainEvent.EventId,
            domainEvent.MessageType,
            JsonSerializer.SerializeToUtf8Bytes(data, data.GetType(), Json),
            metadata.ToUtf8());
    }

#pragma warning restore CA1822

    /// <summary>The domain event, or null when the stored event is not a customer event.</summary>
    public IDomainEvent? Deserialize(StoredEvent stored)
    {
        ArgumentNullException.ThrowIfNull(stored);

        IDomainEvent? domainEvent = stored.EventType switch
        {
            nameof(CustomerCreatedDomainEvent) => Read<DetailsData>(stored) is var d
                ? new CustomerCreatedDomainEvent(d.Id, d.FirstName, d.LastName, d.Dob, d.Address.ToAddress(), Utc(d.OccurredOn), d.OwnerId)
                : null,
            nameof(CustomerUpdatedDomainEvent) => Read<DetailsData>(stored) is var d
                ? new CustomerUpdatedDomainEvent(d.Id, d.FirstName, d.LastName, d.Dob, d.Address.ToAddress(), Utc(d.OccurredOn))
                : null,
            nameof(CustomerDeletedDomainEvent) => Read<DetailsData>(stored) is var d
                ? new CustomerDeletedDomainEvent(d.Id, d.FirstName, d.LastName, d.Dob, d.Address.ToAddress(), (KYCStatus)d.Status, Utc(d.OccurredOn))
                : null,
            nameof(CustomerVerifiedDomainEvent) => Read<VerifiedData>(stored) is var v
                ? new CustomerVerifiedDomainEvent(v.Id, Utc(v.OccurredOn), v.OwnerId)
                : null,
            nameof(CustomerRejectedDomainEvent) => Read<RejectedData>(stored) is var r
                ? new CustomerRejectedDomainEvent(r.Id, r.Reason, Utc(r.OccurredOn))
                : null,
            nameof(CustomerDocumentUploadRequestedDomainEvent) => Read<DocumentRequestedData>(stored) is var q
                ? new CustomerDocumentUploadRequestedDomainEvent(q.Id, q.DocumentId, (DocumentKind)q.Kind, q.ContentType, q.Size, Utc(q.OccurredOn))
                : null,
            nameof(CustomerDocumentUploadedDomainEvent) => Read<DocumentUploadedData>(stored) is var u
                ? new CustomerDocumentUploadedDomainEvent(u.Id, u.DocumentId, (DocumentKind)u.Kind, Utc(u.OccurredOn))
                : null,
            nameof(CustomerImportedDomainEvent) => Read<ImportedData>(stored).ToDomainEvent(),
            _ => null,
        };

        return domainEvent switch
        {
            null => null,
            DomainEvent known => known with { EventId = stored.EventId },
            _ => domainEvent,
        };
    }

    private static T Read<T>(StoredEvent stored) =>
        JsonSerializer.Deserialize<T>(stored.Data.Span, Json)
        ?? throw new InvalidOperationException($"Event {stored.EventId} in {stored.Stream} has no data.");

    private static DateTime Utc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    private static DateTime? Utc(DateTime? value) => value is { } v ? Utc(v) : null;

    // The stored shapes. Property names are the old side log's (PascalCase).

    private sealed record AddressData(string? Street, string? City, string? State, string? Country, string? ZipCode)
    {
        public static AddressData From(Address address) =>
            new(address.Street, address.City, address.State, address.Country, address.ZipCode);

        public Address ToAddress() => new(Street, City, State, Country, ZipCode);
    }

    private sealed record DetailsData(
        Guid Id, string FirstName, string LastName, DateOnly Dob, AddressData Address, int Status, DateTime OccurredOn,
        string? OwnerId);

    private sealed record VerifiedData(Guid Id, DateTime OccurredOn, string? OwnerId);

    private sealed record RejectedData(Guid Id, string Reason, DateTime OccurredOn);

    private sealed record DocumentRequestedData(Guid Id, Guid DocumentId, int Kind, string ContentType, long Size, DateTime OccurredOn);

    private sealed record DocumentUploadedData(Guid Id, Guid DocumentId, int Kind, DateTime OccurredOn);

    private sealed record ImportedDocumentData(
        Guid DocumentId, int Kind, string ContentType, long Size, int Status, DateTime RequestedAt, DateTime? UploadedAt);

    private sealed record ImportedData(
        Guid Id, string FirstName, string LastName, DateOnly Dob, AddressData Address, int Status, string? RejectionReason,
        bool IsDeleted, string? OwnerId, DateTime? DetailsChangedAt, IReadOnlyList<ImportedDocumentData> Documents,
        DateTime OccurredOn)
    {
        public static ImportedData From(CustomerImportedDomainEvent e) => new(
            e.Id, e.FirstName, e.LastName, e.Dob, AddressData.From(e.Address), (int)e.Status, e.RejectionReason, e.IsDeleted,
            e.OwnerId, e.DetailsChangedAt,
            e.Documents.Select(d => new ImportedDocumentData(
                d.DocumentId, (int)d.Kind, d.ContentType, d.Size, (int)d.Status, d.RequestedAt, d.UploadedAt)).ToList(),
            e.OccurredOn);

        public CustomerImportedDomainEvent ToDomainEvent() => new(
            Id, FirstName, LastName, Dob, Address.ToAddress(), (KYCStatus)Status, RejectionReason, IsDeleted, OwnerId,
            Utc(DetailsChangedAt),
            (Documents ?? []).Select(d => new ImportedDocument(
                d.DocumentId, (DocumentKind)d.Kind, d.ContentType, d.Size, (DocumentStatus)d.Status, Utc(d.RequestedAt),
                Utc(d.UploadedAt))).ToList(),
            Utc(OccurredOn));
    }
}
