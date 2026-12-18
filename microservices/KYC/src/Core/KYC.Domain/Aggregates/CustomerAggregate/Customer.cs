using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.Enums;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;

namespace KYC.Domain.Aggregates.CustomerAggregate;

/// <summary>
/// Customer aggregate root: a person going through KYC (know your customer) verification.
/// </summary>
/// <remarks>
/// <para>Lifecycle: <see cref="Register"/> creates a <see cref="KYCStatus.Pending"/> customer, which is then either
/// <see cref="Verify">verified</see> or <see cref="Reject">rejected</see>. Changing the details of a verified or
/// rejected customer sends it back to pending, because what was checked is no longer what is on file.
/// A <see cref="Delete">deleted</see> customer accepts no further changes.</para>
/// <para>Event sourced (ADR 0006): every state change is a domain event, built by the behaviour, applied to the state
/// by <see cref="Mutate"/> and stored in the customer's stream; <see cref="Rehydrate"/> rebuilds a customer by replaying
/// its stream through the same <see cref="Mutate"/>. Value objects (<see cref="PersonName"/>, <see cref="DateOfBirth"/>,
/// <see cref="ValueObjects.Address"/>) validate themselves, so the aggregate only guards its own rules.</para>
/// </remarks>
public sealed class Customer : AggregateRoot<Guid>
{
    /// <summary>Maximum length of <see cref="RejectionReason"/>.</summary>
    public const int MaxRejectionReasonLength = 500;

    /// <summary>The largest document a customer may upload, in bytes (10 MiB).</summary>
    public const long MaxDocumentSize = 10 * 1024 * 1024;

    /// <summary>How many documents (requested or uploaded) one customer may have.</summary>
    public const int MaxDocuments = 20;

    /// <summary>Maximum length of <see cref="OwnerId"/> (an identity provider's user id, the token's <c>sub</c>).</summary>
    public const int MaxOwnerIdLength = 200;

    /// <summary>The media types a document may have: JPEG and PNG photos or scans, and PDF.</summary>
    public static readonly IReadOnlySet<string> DocumentContentTypes =
        new HashSet<string>(StringComparer.Ordinal) { "image/jpeg", "image/png", "application/pdf" };

    private readonly List<CustomerDocument> _documents = [];

    /// <summary>An empty customer, given its id and state by its first event.</summary>
    private Customer()
    {
        Name = null!;
        DateOfBirth = null!;
        Address = Address.Empty;
    }

    public PersonName Name { get; private set; }

    public DateOfBirth DateOfBirth { get; private set; }

    /// <summary>Never null; <see cref="Address.Empty"/> when unknown.</summary>
    public Address Address { get; private set; }

    public KYCStatus Status { get; private set; }

    /// <summary>Why verification failed. Only set while <see cref="Status"/> is <see cref="KYCStatus.Rejected"/>.</summary>
    public string? RejectionReason { get; private set; }

    public bool IsDeleted { get; private set; }

    /// <summary>
    /// The user the customer record belongs to: the identity provider's user id (the access token's <c>sub</c>) of
    /// whoever registered it. Null when it was registered without authentication (or by an operator tool). Never changes.
    /// </summary>
    public string? OwnerId { get; private set; }

    /// <summary>
    /// When the details on file (name, date of birth, address) were submitted: at registration, then at every update
    /// that changed them (UTC). A screening result about older details is stale (<see cref="WasChangedAfter"/>).
    /// Null only for customers registered before this was recorded.
    /// </summary>
    public DateTime? DetailsChangedAt { get; private set; }

    /// <summary>The documents the customer has supplied or is supplying, in the order they were requested.</summary>
    public IReadOnlyList<CustomerDocument> Documents => _documents.AsReadOnly();

    /// <summary>
    /// Rebuilds a customer from its stored events, oldest first. <see cref="AggregateRoot{TId}.Version"/> is then the
    /// revision of the last one, and nothing is pending.
    /// </summary>
    /// <exception cref="ArgumentException">The history is empty, or does not start with the customer's registration (or import).</exception>
    public static Customer Rehydrate(IEnumerable<IDomainEvent> history)
    {
        ArgumentNullException.ThrowIfNull(history);
        var events = history as IReadOnlyList<IDomainEvent> ?? history.ToList();
        if (events.Count == 0 || events[0] is not (CustomerCreatedDomainEvent or CustomerImportedDomainEvent))
        {
            throw new ArgumentException("A customer's history starts with its registration or its import.", nameof(history));
        }

        var customer = new Customer();
        customer.LoadFromHistory(events);
        return customer;
    }

    /// <summary>Registers a new, pending customer and raises <see cref="CustomerCreatedDomainEvent"/>.</summary>
    /// <param name="address">The address, or null when the customer supplied none.</param>
    /// <param name="clock">Stamps the event.</param>
    /// <param name="ownerId">
    /// The user registering the customer (the token's <c>sub</c>), or null without authentication. At most
    /// <see cref="MaxOwnerIdLength"/> characters.
    /// </param>
    /// <param name="id">
    /// The new customer's id, or null for a new random one. A registration that carries an idempotency key passes the id
    /// derived from it, so a repeat of the same registration lands on the same stream.
    /// </param>
    /// <exception cref="DomainException">The owner id is blank or too long.</exception>
    public static Customer Register(
        PersonName name, DateOfBirth dateOfBirth, Address? address, TimeProvider clock, string? ownerId = null,
        Guid? id = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(dateOfBirth);
        ArgumentNullException.ThrowIfNull(clock);

        if (ownerId is not null && (string.IsNullOrWhiteSpace(ownerId) || ownerId.Length > MaxOwnerIdLength))
        {
            throw new DomainException($"An owner id must be 1 to {MaxOwnerIdLength} characters.");
        }

        if (id == Guid.Empty)
        {
            throw new ArgumentException("A customer id must not be empty.", nameof(id));
        }

        var customer = new Customer();
        customer.Apply(new CustomerCreatedDomainEvent(
            id ?? Guid.NewGuid(), name.FirstName, name.LastName, dateOfBirth.Value, address ?? Address.Empty, Now(clock),
            ownerId));

        return customer;
    }

    /// <summary>
    /// Replaces the customer's details and raises <see cref="CustomerUpdatedDomainEvent"/>. A verified or rejected
    /// customer goes back to <see cref="KYCStatus.Pending"/>. Supplying the current details changes nothing and raises no event.
    /// </summary>
    /// <exception cref="DomainException">The customer is deleted.</exception>
    public void UpdateDetails(PersonName name, DateOfBirth dateOfBirth, Address? address, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(dateOfBirth);
        ArgumentNullException.ThrowIfNull(clock);
        EnsureNotDeleted();

        address ??= Address.Empty;
        if (Name == name && DateOfBirth == dateOfBirth && Address == address)
        {
            return;
        }

        Apply(new CustomerUpdatedDomainEvent(
            Id, name.FirstName, name.LastName, dateOfBirth.Value, address, Now(clock)));
    }

    /// <summary>
    /// Whether the details on file were submitted after <paramref name="instant"/> (UTC). A check made at that instant
    /// (a screening result) was about details the customer has since replaced, so it no longer applies.
    /// </summary>
    public bool WasChangedAfter(DateTime instant) => DetailsChangedAt is { } changedAt && changedAt > instant;

    /// <summary>Whether <paramref name="userId"/> (a token's <c>sub</c>) owns this customer. Never true for a null or unowned id.</summary>
    public bool IsOwnedBy(string? userId) => OwnerId is not null && userId is not null && string.Equals(OwnerId, userId, StringComparison.Ordinal);

    /// <summary>
    /// Marks a pending customer as verified and raises <see cref="CustomerVerifiedDomainEvent"/>. Verifying a customer
    /// that is already verified changes nothing and raises no event, so a retried decision is harmless.
    /// </summary>
    /// <exception cref="DomainException">The customer is deleted or rejected.</exception>
    public void Verify(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        EnsureNotDeleted();
        if (Status == KYCStatus.Verified)
        {
            return;
        }

        EnsurePending("verified");

        Apply(new CustomerVerifiedDomainEvent(Id, Now(clock), OwnerId));
    }

    /// <summary>
    /// Marks a pending customer as rejected and raises <see cref="CustomerRejectedDomainEvent"/>. Rejecting a customer
    /// that is already rejected for the same reason changes nothing and raises no event, so a retried decision is
    /// harmless; another reason is a different decision and is refused.
    /// </summary>
    /// <param name="reason">Why verification failed. Required, at most <see cref="MaxRejectionReasonLength"/> characters.</param>
    /// <exception cref="DomainException">
    /// The reason is invalid, or the customer is deleted, verified, or already rejected for another reason.
    /// </exception>
    public void Reject(string reason, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        EnsureNotDeleted();

        var trimmed = reason?.Trim() ?? string.Empty;
        if (Status == KYCStatus.Rejected && string.Equals(RejectionReason, trimmed, StringComparison.Ordinal))
        {
            return;
        }

        EnsurePending("rejected");

        if (trimmed.Length == 0)
        {
            throw new DomainException("A rejection needs a reason.");
        }

        if (trimmed.Length > MaxRejectionReasonLength)
        {
            throw new DomainException($"The rejection reason must not be longer than {MaxRejectionReasonLength} characters.");
        }

        Apply(new CustomerRejectedDomainEvent(Id, trimmed, Now(clock)));
    }

    /// <summary>
    /// Deletes the customer (soft delete) and raises <see cref="CustomerDeletedDomainEvent"/>. Deleting a deleted
    /// customer changes nothing and raises no event.
    /// </summary>
    public void Delete(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (IsDeleted)
        {
            return;
        }

        Apply(new CustomerDeletedDomainEvent(
            Id, Name.FirstName, Name.LastName, DateOfBirth.Value, Address, Status, Now(clock)));
    }

    /// <summary>
    /// Starts a document upload: records a <see cref="DocumentStatus.Pending"/> document and raises
    /// <see cref="CustomerDocumentUploadRequestedDomainEvent"/>. The status of the customer does not change.
    /// </summary>
    /// <param name="contentType">One of <see cref="DocumentContentTypes"/> (case-insensitive).</param>
    /// <param name="size">The file size in bytes: at least 1, at most <see cref="MaxDocumentSize"/>.</param>
    /// <returns>The new document; its id names the file in storage.</returns>
    /// <exception cref="DomainException">
    /// The customer is deleted or already has <see cref="MaxDocuments"/> documents, or the type or size is not allowed.
    /// </exception>
    public CustomerDocument RequestDocumentUpload(DocumentKind kind, string contentType, long size, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        EnsureNotDeleted();

        if (!Enum.IsDefined(kind))
        {
            throw new DomainException($"Unknown document kind: {kind}.");
        }

        var type = NormaliseContentType(contentType);
        if (!DocumentContentTypes.Contains(type))
        {
            throw new DomainException(
                $"A document must be one of: {string.Join(", ", DocumentContentTypes.Order(StringComparer.Ordinal))}.");
        }

        if (size is < 1 or > MaxDocumentSize)
        {
            throw new DomainException($"A document must be between 1 byte and {MaxDocumentSize / (1024 * 1024)} MiB.");
        }

        if (_documents.Count >= MaxDocuments)
        {
            throw new DomainException($"A customer can have at most {MaxDocuments} documents.");
        }

        var documentId = Guid.NewGuid();
        Apply(new CustomerDocumentUploadRequestedDomainEvent(Id, documentId, kind, type, size, Now(clock)));

        return _documents[^1];
    }

    /// <summary>
    /// Confirms that a requested document arrived in storage as declared, marks it
    /// <see cref="DocumentStatus.Uploaded"/> and raises <see cref="CustomerDocumentUploadedDomainEvent"/>.
    /// Confirming a document that is already uploaded changes nothing and raises no event.
    /// </summary>
    /// <param name="storedSize">The size of the stored file, in bytes.</param>
    /// <param name="storedContentType">The media type the file was stored with.</param>
    /// <exception cref="DomainException">
    /// The customer is deleted, has no such document, or the stored file differs from what was declared.
    /// </exception>
    public void CompleteDocumentUpload(Guid documentId, long storedSize, string? storedContentType, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        EnsureNotDeleted();

        var document = _documents.Find(d => d.Id == documentId)
            ?? throw new DomainException($"The customer has no document {documentId}.");

        if (document.Status == DocumentStatus.Uploaded)
        {
            return;
        }

        if (storedSize != document.Size || NormaliseContentType(storedContentType) != document.ContentType)
        {
            throw new DomainException(
                "The stored file does not match the declared document: upload it again with the declared type and size.");
        }

        Apply(new CustomerDocumentUploadedDomainEvent(Id, document.Id, document.Kind, Now(clock)));
    }

    /// <inheritdoc />
    protected override void Mutate(IDomainEvent domainEvent)
    {
        switch (domainEvent)
        {
            case CustomerCreatedDomainEvent created:
                RestoreId(created.Id);
                SetDetails(created);
                Status = KYCStatus.Pending;
                OwnerId = created.OwnerId;
                break;

            case CustomerUpdatedDomainEvent updated:
                SetDetails(updated);
                Status = KYCStatus.Pending;
                RejectionReason = null;
                break;

            case CustomerVerifiedDomainEvent:
                Status = KYCStatus.Verified;
                break;

            case CustomerRejectedDomainEvent rejected:
                Status = KYCStatus.Rejected;
                RejectionReason = rejected.Reason;
                break;

            case CustomerDeletedDomainEvent:
                IsDeleted = true;
                break;

            case CustomerDocumentUploadRequestedDomainEvent requested:
                _documents.Add(new CustomerDocument(
                    requested.DocumentId, requested.Kind, requested.ContentType, requested.Size, requested.OccurredOn));
                break;

            case CustomerDocumentUploadedDomainEvent uploaded:
                _documents.Find(d => d.Id == uploaded.DocumentId)?.MarkUploaded(uploaded.OccurredOn);
                break;

            case CustomerImportedDomainEvent imported:
                RestoreId(imported.Id);
                Name = PersonName.Restore(imported.FirstName, imported.LastName);
                DateOfBirth = DateOfBirth.Restore(imported.Dob);
                Address = imported.Address;
                Status = imported.Status;
                RejectionReason = imported.RejectionReason;
                IsDeleted = imported.IsDeleted;
                OwnerId = imported.OwnerId;
                DetailsChangedAt = imported.DetailsChangedAt;
                _documents.Clear();
                _documents.AddRange(imported.Documents.Select(d => CustomerDocument.Restore(
                    d.DocumentId, d.Kind, d.ContentType, d.Size, d.Status, d.RequestedAt, d.UploadedAt)));
                break;

            default:
                throw new ArgumentException($"A customer does not know the event {domainEvent.MessageType}.", nameof(domainEvent));
        }
    }

    /// <summary>The details a registration or an update submitted; they were submitted when the event happened.</summary>
    private void SetDetails(CustomerBaseDomainEvent details)
    {
        Name = PersonName.Restore(details.FirstName, details.LastName);
        DateOfBirth = DateOfBirth.Restore(details.Dob);
        Address = details.Address;
        DetailsChangedAt = details.OccurredOn;
    }

    private static string NormaliseContentType(string? contentType) =>
        contentType?.Trim().ToLowerInvariant() ?? string.Empty;

    private void EnsureNotDeleted()
    {
        if (IsDeleted)
        {
            throw new DomainException("The customer has been deleted.");
        }
    }

    private void EnsurePending(string outcome)
    {
        if (Status != KYCStatus.Pending)
        {
            throw new DomainException(
                $"Only a pending customer can be {outcome}; this customer is {Status.ToString().ToLowerInvariant()}.");
        }
    }

    private static DateTime Now(TimeProvider clock) => clock.GetUtcNow().UtcDateTime;
}
