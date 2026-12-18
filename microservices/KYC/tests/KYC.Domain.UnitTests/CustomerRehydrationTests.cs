using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.Enums;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;

namespace KYC.Domain.UnitTests;

/// <summary>
/// The customer is event sourced (ADR 0006): replaying the events a customer raised rebuilds the same customer, and its
/// version is the revision of its last event.
/// </summary>
public class CustomerRehydrationTests
{
    private static readonly FixedTimeProvider Clock = new(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));

    private static Customer Register(string? owner = "user-1", Guid? id = null) => Customer.Register(
        PersonName.Create("Ada", "Lovelace"), DateOfBirth.Create(new DateOnly(1990, 5, 17), Clock),
        new Address("1 Main St", "London", null, "UK", "N1"), Clock, owner, id);

    /// <summary>Runs <paramref name="changes"/> and returns the customer with every event it raised.</summary>
    private static (Customer Customer, List<IDomainEvent> History) Live(params Action<Customer>[] changes)
    {
        var customer = Register();
        var history = customer.DomainEvents.ToList();
        customer.MarkCommitted();
        foreach (var change in changes)
        {
            change(customer);
            history.AddRange(customer.DomainEvents);
            customer.MarkCommitted();
        }

        return (customer, history);
    }

    private static void AssertSameState(Customer expected, Customer actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.DateOfBirth, actual.DateOfBirth);
        Assert.Equal(expected.Address, actual.Address);
        Assert.Equal(expected.Status, actual.Status);
        Assert.Equal(expected.RejectionReason, actual.RejectionReason);
        Assert.Equal(expected.IsDeleted, actual.IsDeleted);
        Assert.Equal(expected.OwnerId, actual.OwnerId);
        Assert.Equal(expected.DetailsChangedAt, actual.DetailsChangedAt);
        Assert.Equal(expected.Version, actual.Version);
        Assert.Equal(
            expected.Documents.Select(d => (d.Id, d.Kind, d.ContentType, d.Size, d.Status, d.RequestedAt, d.UploadedAt)),
            actual.Documents.Select(d => (d.Id, d.Kind, d.ContentType, d.Size, d.Status, d.RequestedAt, d.UploadedAt)));
    }

    [Fact]
    public void A_new_customer_has_version_minus_one_and_its_registration_pending()
    {
        var customer = Register();

        Assert.Equal(-1, customer.Version);
        var created = Assert.IsType<CustomerCreatedDomainEvent>(Assert.Single(customer.DomainEvents));
        Assert.Equal("user-1", created.OwnerId);
        Assert.Equal(customer.Id, created.Id);
    }

    [Fact]
    public void Marking_the_events_stored_moves_the_version_past_them()
    {
        var customer = Register();
        customer.MarkCommitted();
        customer.Verify(Clock);
        customer.MarkCommitted();

        Assert.Equal(1, customer.Version);
        Assert.Empty(customer.DomainEvents);
    }

    [Fact]
    public void A_given_id_is_used_and_an_empty_one_is_refused()
    {
        var id = Guid.NewGuid();

        Assert.Equal(id, Register(id: id).Id);
        Assert.Throws<ArgumentException>(() => Register(id: Guid.Empty));
    }

    [Fact]
    public void Replaying_a_registration_rebuilds_the_customer()
    {
        var (live, history) = Live();

        AssertSameState(live, Customer.Rehydrate(history));
    }

    [Fact]
    public void Replaying_a_whole_lifecycle_rebuilds_every_field()
    {
        Guid documentId = default;
        var (live, history) = Live(
            c => c.Reject("Blurry", Clock),
            c => c.UpdateDetails(PersonName.Create("Ada", "Byron"), DateOfBirth.Create(new DateOnly(1991, 1, 2), Clock), null, Clock),
            c => documentId = c.RequestDocumentUpload(DocumentKind.Selfie, "image/png", 42, Clock).Id,
            c => c.CompleteDocumentUpload(documentId, 42, "image/png", Clock),
            c => c.RequestDocumentUpload(DocumentKind.ProofOfAddress, "application/pdf", 7, Clock),
            c => c.Verify(Clock),
            c => c.Delete(Clock));

        var rebuilt = Customer.Rehydrate(history);

        AssertSameState(live, rebuilt);
        Assert.Equal(KYCStatus.Verified, rebuilt.Status);
        Assert.True(rebuilt.IsDeleted);
        Assert.Null(rebuilt.RejectionReason);
        Assert.Equal("Byron", rebuilt.Name.LastName);
        Assert.Equal(Address.Empty, rebuilt.Address);
        Assert.Equal(7, rebuilt.Version);
        Assert.Empty(rebuilt.DomainEvents);
    }

    [Fact]
    public void A_rehydrated_customer_keeps_the_rules_and_raises_new_events_from_its_version()
    {
        var (_, history) = Live(c => c.Verify(Clock));
        var rebuilt = Customer.Rehydrate(history);

        Assert.Throws<DomainException>(() => rebuilt.Reject("Too late", Clock));
        rebuilt.Verify(Clock);
        Assert.Empty(rebuilt.DomainEvents);

        rebuilt.Delete(Clock);
        Assert.IsType<CustomerDeletedDomainEvent>(Assert.Single(rebuilt.DomainEvents));
        Assert.Equal(1, rebuilt.Version);
    }

    [Fact]
    public void The_details_were_submitted_when_their_event_happened()
    {
        var (_, history) = Live();
        var rebuilt = Customer.Rehydrate(history);

        Assert.Equal(Clock.GetUtcNow().UtcDateTime, rebuilt.DetailsChangedAt);
    }

    [Fact]
    public void An_import_replaces_the_state_and_later_events_apply_on_top()
    {
        var id = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        var at = Clock.GetUtcNow().UtcDateTime;
        var imported = new CustomerImportedDomainEvent(
            id, "Grace", "Hopper", new DateOnly(1906, 12, 9), Address.Empty, KYCStatus.Rejected, "Old reason", false, "user-9",
            at.AddDays(-1), [new ImportedDocument(documentId, DocumentKind.IdentityDocument, "application/pdf", 9, DocumentStatus.Pending, at, null)],
            at);

        var customer = Customer.Rehydrate([imported]);
        customer.UpdateDetails(PersonName.Create("Grace", "Murray"), DateOfBirth.Create(new DateOnly(1906, 12, 9), Clock), null, Clock);
        customer.CompleteDocumentUpload(documentId, 9, "application/pdf", Clock);

        Assert.Equal(id, customer.Id);
        Assert.Equal("user-9", customer.OwnerId);
        Assert.Equal(KYCStatus.Pending, customer.Status);
        Assert.Null(customer.RejectionReason);
        Assert.Equal(DocumentStatus.Uploaded, Assert.Single(customer.Documents).Status);
        Assert.Equal(0, customer.Version);
    }

    [Fact]
    public void A_history_must_start_with_the_registration_or_an_import()
    {
        Assert.Throws<ArgumentException>(() => Customer.Rehydrate([]));
        Assert.Throws<ArgumentException>(() => Customer.Rehydrate([new CustomerVerifiedDomainEvent(Guid.NewGuid(), DateTime.UtcNow)]));
    }
}
