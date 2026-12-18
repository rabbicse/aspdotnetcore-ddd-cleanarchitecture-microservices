using System.Text;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.Enums;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;
using KYC.Write.Infrastructure.EventSourcing;

namespace KYC.Infrastructure.UnitTests.Write;

/// <summary>The stored shape of the customer's events: every event round-trips, and the old side log stays readable.</summary>
public class CustomerEventSerializerTests
{
    private static readonly CustomerEventSerializer Serializer = new();
    private static readonly DateTime At = new(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Id = Guid.Parse("3f2c1a8e-1111-4222-8333-444455556666");
    private static readonly Guid DocumentId = Guid.Parse("9a2c1a8e-1111-4222-8333-444455556666");

    private static StoredEvent Stored(EventToAppend e, long revision = 0) =>
        new("customer-" + Id, e.EventId, e.EventType, e.Data, e.Metadata, revision, new GlobalPosition(1, 1), At);

    private static StoredEvent Stored(string type, string json, Guid? eventId = null) =>
        new("customer-" + Id, eventId ?? Guid.NewGuid(), type, Encoding.UTF8.GetBytes(json), ReadOnlyMemory<byte>.Empty, 0,
            new GlobalPosition(1, 1), At);

    public static TheoryData<IDomainEvent> Events() =>
    [
        new CustomerCreatedDomainEvent(Id, "Ada", "Lovelace", new DateOnly(1990, 5, 17), new Address("1 Main St", "London", "", "UK", "N1"), At, "user-1"),
        new CustomerUpdatedDomainEvent(Id, "Ada", "Byron", new DateOnly(1990, 5, 17), Address.Empty, At),
        new CustomerVerifiedDomainEvent(Id, At, "user-1"),
        new CustomerRejectedDomainEvent(Id, "Blurry", At),
        new CustomerDeletedDomainEvent(Id, "Ada", "Lovelace", new DateOnly(1990, 5, 17), Address.Empty, KYCStatus.Verified, At),
        new CustomerDocumentUploadRequestedDomainEvent(Id, DocumentId, DocumentKind.Selfie, "image/png", 42, At),
        new CustomerDocumentUploadedDomainEvent(Id, DocumentId, DocumentKind.Selfie, At),
        new CustomerImportedDomainEvent(Id, "Ada", "Lovelace", new DateOnly(1990, 5, 17), Address.Empty, KYCStatus.Rejected,
            "Blurry", false, "user-1", At,
            [new ImportedDocument(DocumentId, DocumentKind.ProofOfAddress, "application/pdf", 7, DocumentStatus.Uploaded, At, At)], At),
    ];

    [Theory]
    [MemberData(nameof(Events))]
    public void Every_customer_event_round_trips_with_its_id_and_type(IDomainEvent domainEvent)
    {
        var stored = Serializer.Serialize(domainEvent, new EventMetadata());

        var read = Serializer.Deserialize(Stored(stored));

        Assert.Equal(domainEvent.MessageType, stored.EventType);
        Assert.Equal(domainEvent.EventId, stored.EventId);
        Assert.NotNull(read);
        Assert.Equal(domainEvent.GetType(), read.GetType());
        Assert.Equal(domainEvent.EventId, read.EventId);
        Assert.Equal(domainEvent.OccurredOn, read.OccurredOn);
        Assert.Equal(DateTimeKind.Utc, read.OccurredOn.Kind);
        Assert.Equal(
            Encoding.UTF8.GetString(stored.Data),
            Encoding.UTF8.GetString(Serializer.Serialize(read, new EventMetadata()).Data));
    }

    [Fact]
    public void A_registration_written_by_the_old_side_log_is_read_without_an_owner()
    {
        // What EventStoreRepository stored before ADR 0006: the domain event serialized as it was, enums as numbers.
        const string json = """
            {"Id":"3f2c1a8e-1111-4222-8333-444455556666","FirstName":"Ada","LastName":"Lovelace","Dob":"1990-05-17",
             "Address":{"Street":"1 Main St","City":"London","State":"","Country":"UK","ZipCode":"N1","IsEmpty":false},
             "Status":0,"AggregateId":"3f2c1a8e-1111-4222-8333-444455556666","OccurredOn":"2026-12-15T10:00:00Z",
             "EventId":"11111111-2222-4333-8444-555555555555","MessageType":"CustomerCreatedDomainEvent"}
            """;
        var storedId = Guid.NewGuid();

        var created = Assert.IsType<CustomerCreatedDomainEvent>(Serializer.Deserialize(Stored("CustomerCreatedDomainEvent", json, storedId)));

        Assert.Equal(storedId, created.EventId);
        Assert.Equal(Id, created.Id);
        Assert.Equal("London", created.Address.City);
        Assert.Equal(new DateOnly(1990, 5, 17), created.Dob);
        Assert.Null(created.OwnerId);
        Assert.Equal(At, created.OccurredOn);
    }

    [Fact]
    public void An_old_stream_rehydrates_to_the_customer_it_describes()
    {
        var history = new[]
        {
            Stored("CustomerCreatedDomainEvent", """{"Id":"3f2c1a8e-1111-4222-8333-444455556666","FirstName":"Ada","LastName":"Lovelace","Dob":"1990-05-17","Address":{"Street":"","City":"","State":"","Country":"","ZipCode":""},"Status":0,"OccurredOn":"2026-12-15T10:00:00Z"}"""),
            Stored("CustomerRejectedDomainEvent", """{"Id":"3f2c1a8e-1111-4222-8333-444455556666","Reason":"Blurry","OccurredOn":"2026-12-15T11:00:00Z","AggregateId":"3f2c1a8e-1111-4222-8333-444455556666"}"""),
            Stored("CustomerDocumentUploadRequestedDomainEvent", """{"Id":"3f2c1a8e-1111-4222-8333-444455556666","DocumentId":"9a2c1a8e-1111-4222-8333-444455556666","Kind":1,"ContentType":"image/png","Size":42,"OccurredOn":"2026-12-15T12:00:00Z"}"""),
        };

        var customer = Customer.Rehydrate(history.Select(e => Serializer.Deserialize(e)!).ToList());

        Assert.Equal(KYCStatus.Rejected, customer.Status);
        Assert.Equal("Blurry", customer.RejectionReason);
        Assert.Equal(DocumentKind.Selfie, Assert.Single(customer.Documents).Kind);
        Assert.Equal(2, customer.Version);
    }

    [Fact]
    public void An_unknown_event_type_is_not_a_customer_event()
    {
        Assert.Null(Serializer.Deserialize(Stored("SomethingElse", "{}")));
    }

    [Fact]
    public void Metadata_carries_the_idempotency_records_and_unreadable_metadata_is_empty()
    {
        var record = new KYC.Application.Abstractions.Idempotency.IdempotencyRecord("k", "customers.create", "h", 201, "{}", At);
        var metadata = EventMetadata.From(EventMetadata.Capture([record]).ToUtf8());

        Assert.Equal(record, Assert.Single(metadata.Idempotency));
        Assert.Empty(EventMetadata.From(Encoding.UTF8.GetBytes("not json")).Idempotency);
        Assert.Empty(EventMetadata.From(ReadOnlyMemory<byte>.Empty).Idempotency);
    }
}
