using Notification.Domain.SeedWork;

namespace Notification.Domain.Notifications;

/// <summary>
/// The <c>Notification</c> aggregate: one message sent (or being sent) to one customer because of one event.
/// Named <c>CustomerNotification</c> so it does not clash with the service's root namespace.
/// </summary>
/// <remarks>
/// <para>
/// Identity in the business sense is <c>(SourceEventId, CustomerId, Template)</c>, unique in the database: a transfer
/// event makes two notifications (sender and recipient), every other event one. A notification that is
/// <see cref="NotificationStatus.Sent"/> is never sent again, which makes sending idempotent even when an event is
/// redelivered or a retry follows a half-done fan-out.
/// </para>
/// <para>
/// No personal data: events carry ids only, so the recipient is a synthetic address derived from the customer id
/// (<see cref="EmailAddressFor"/>). Looking up a real, consented contact address is out of scope.
/// </para>
/// </remarks>
public sealed class CustomerNotification : AggregateRoot<Guid>
{
    /// <summary>The domain of the synthetic recipient addresses (reserved for examples, RFC 2606).</summary>
    public const string RecipientDomain = "wallet.example";

    public const int MaxEventNameLength = 200;
    public const int MaxRecipientLength = 320;
    public const int MaxErrorLength = 1000;

    /// <summary>For EF Core.</summary>
    private CustomerNotification() { }

    private CustomerNotification(
        Guid id, Guid sourceEventId, string sourceEventName, Guid customerId, NotificationTemplate template, DateTime nowUtc)
        : base(id)
    {
        SourceEventId = sourceEventId;
        SourceEventName = sourceEventName;
        CustomerId = customerId;
        Template = template;
        Channel = NotificationChannel.Email;
        Recipient = EmailAddressFor(customerId);
        Status = NotificationStatus.Pending;
        CreatedOnUtc = nowUtc;
    }

    /// <summary>The id of the integration event that caused it.</summary>
    public Guid SourceEventId { get; private set; }

    /// <summary>The wire name of that event (for example <c>wallet.topped-up.v1</c>).</summary>
    public string SourceEventName { get; private set; } = string.Empty;

    public Guid CustomerId { get; private set; }

    public NotificationTemplate Template { get; private set; }

    public NotificationChannel Channel { get; private set; }

    /// <summary>The synthetic address it goes to (<c>customer-{customerId}@wallet.example</c>).</summary>
    public string Recipient { get; private set; } = string.Empty;

    public NotificationStatus Status { get; private set; }

    /// <summary>Send attempts so far, failed or not.</summary>
    public int Attempts { get; private set; }

    /// <summary>The last failure (exception type and message, truncated), or null.</summary>
    public string? LastError { get; private set; }

    public DateTime CreatedOnUtc { get; private set; }

    public DateTime? LastAttemptOnUtc { get; private set; }

    public DateTime? SentOnUtc { get; private set; }

    /// <summary>Records a new notification for a customer, <see cref="NotificationStatus.Pending"/>.</summary>
    /// <exception cref="DomainException">An id is empty, the event name is missing or the template is unknown.</exception>
    public static CustomerNotification Create(
        Guid sourceEventId, string sourceEventName, Guid customerId, NotificationTemplate template, DateTimeOffset now)
    {
        if (sourceEventId == Guid.Empty)
        {
            throw new DomainException("A notification needs the id of the event that caused it.");
        }

        if (customerId == Guid.Empty)
        {
            throw new DomainException("A notification needs a customer.");
        }

        if (string.IsNullOrWhiteSpace(sourceEventName) || sourceEventName.Length > MaxEventNameLength)
        {
            throw new DomainException($"A notification needs the event's name (at most {MaxEventNameLength} characters).");
        }

        if (!Enum.IsDefined(template))
        {
            throw new DomainException($"Unknown notification template {(int)template}.");
        }

        return new CustomerNotification(
            Guid.CreateVersion7(now), sourceEventId, sourceEventName, customerId, template, now.UtcDateTime);
    }

    /// <summary>The synthetic address of a customer: <c>customer-{customerId}@wallet.example</c> (lower-case id).</summary>
    public static string EmailAddressFor(Guid customerId) => $"customer-{customerId:D}@{RecipientDomain}";

    /// <summary>The mail server accepted the message.</summary>
    /// <exception cref="DomainException">It was already sent.</exception>
    public void RecordSent(DateTimeOffset now)
    {
        EnsureNotSent();
        Attempts++;
        Status = NotificationStatus.Sent;
        LastAttemptOnUtc = now.UtcDateTime;
        SentOnUtc = now.UtcDateTime;
        LastError = null;
    }

    /// <summary>An attempt failed; the consumer will retry it (or dead-letter the event after its last attempt).</summary>
    /// <exception cref="DomainException">It was already sent.</exception>
    public void RecordFailure(string error, DateTimeOffset now)
    {
        EnsureNotSent();
        Attempts++;
        Status = NotificationStatus.Failed;
        LastAttemptOnUtc = now.UtcDateTime;
        LastError = string.IsNullOrWhiteSpace(error) ? "unknown error"
            : error.Length <= MaxErrorLength ? error : error[..MaxErrorLength];
    }

    private void EnsureNotSent()
    {
        if (Status == NotificationStatus.Sent)
        {
            throw new DomainException("The notification was already sent.");
        }
    }

    protected override Guid GenerateNewId() => Guid.CreateVersion7();
}
