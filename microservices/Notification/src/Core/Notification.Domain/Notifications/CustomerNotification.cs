using Notification.Domain.SeedWork;

namespace Notification.Domain.Notifications;

/// <summary>
/// The <c>Notification</c> aggregate: one message sent (or being sent) to one customer because of one event.
/// Named <c>CustomerNotification</c> so it does not clash with the service's root namespace.
/// </summary>
/// <remarks>
/// <para>
/// Identity in the business sense is the <see cref="DeduplicationKey"/>, unique in the database: the template plus the
/// business fact it tells about (the wallet, top-up, transfer or withdrawal id; for a KYC rejection the customer and
/// the time of the rejection), never the Kafka event id. So the same fact published twice under two event ids is still
/// one notification. A transfer makes two (sender and recipient: two templates), every other fact one. A notification
/// that is <see cref="NotificationStatus.Sent"/> is never sent again.
/// </para>
/// <para>
/// Every attempt is recorded <see cref="NotificationStatus.Sending"/> before the SMTP call and
/// <see cref="NotificationStatus.Sent"/> or <see cref="NotificationStatus.Failed"/> after it. A notification found
/// <c>Sending</c> means the process died mid-attempt: the mail server may or may not have the message. It is sent again
/// (at least once), with the same <see cref="MessageId"/>, so a server or a mail client that deduplicates by
/// <c>Message-ID</c> shows it once.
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
    public const int MaxDeduplicationKeyLength = 200;
    public const int MaxRecipientLength = 320;
    public const int MaxErrorLength = 1000;

    /// <summary>For EF Core.</summary>
    private CustomerNotification() { }

    private CustomerNotification(
        Guid id, string deduplicationKey, Guid sourceEventId, string sourceEventName, Guid customerId,
        NotificationTemplate template, DateTime nowUtc)
        : base(id)
    {
        DeduplicationKey = deduplicationKey;
        SourceEventId = sourceEventId;
        SourceEventName = sourceEventName;
        CustomerId = customerId;
        Template = template;
        Channel = NotificationChannel.Email;
        Recipient = EmailAddressFor(customerId);
        Status = NotificationStatus.Pending;
        CreatedOnUtc = nowUtc;
    }

    /// <summary>
    /// What makes it one message: the template and the business fact (<see cref="KeyFor"/>), for example
    /// <c>TransferSent:{transferId}</c>. Unique.
    /// </summary>
    public string DeduplicationKey { get; private set; } = string.Empty;

    /// <summary>The id of the integration event that caused it (the first one, if the fact was published twice).</summary>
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

    /// <summary>
    /// The email's <c>Message-ID</c> (without angle brackets): the same for every attempt, so a resend after an
    /// uncertain attempt can be recognised as the same message.
    /// </summary>
    public string MessageId => $"notification-{Id:N}@{RecipientDomain}";

    /// <summary>
    /// The deduplication key of <paramref name="template"/> about the business fact <paramref name="reference"/>:
    /// <c>{Template}:{reference}</c>.
    /// </summary>
    public static string KeyFor(NotificationTemplate template, string reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            throw new DomainException("A notification key needs a reference to the business fact.");
        }

        return $"{template}:{reference}";
    }

    /// <summary>Records a new notification for a customer, <see cref="NotificationStatus.Pending"/>.</summary>
    /// <exception cref="DomainException">
    /// The key is missing or too long, an id is empty, the event name is missing or the template is unknown.
    /// </exception>
    public static CustomerNotification Create(
        string deduplicationKey, Guid sourceEventId, string sourceEventName, Guid customerId, NotificationTemplate template,
        DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(deduplicationKey) || deduplicationKey.Length > MaxDeduplicationKeyLength)
        {
            throw new DomainException($"A notification needs a deduplication key (at most {MaxDeduplicationKeyLength} characters).");
        }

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
            Guid.CreateVersion7(now), deduplicationKey, sourceEventId, sourceEventName, customerId, template, now.UtcDateTime);
    }

    /// <summary>The synthetic address of a customer: <c>customer-{customerId}@wallet.example</c> (lower-case id).</summary>
    public static string EmailAddressFor(Guid customerId) => $"customer-{customerId:D}@{RecipientDomain}";

    /// <summary>
    /// Starts an attempt: <see cref="NotificationStatus.Sending"/>, counted. Record it (commit) before calling the mail
    /// server, so a crash during the call leaves a trace.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> if the previous attempt never finished (it was <c>Sending</c>): its outcome is unknown and
    /// the mail server may already have the message.
    /// </returns>
    /// <exception cref="DomainException">It was already sent.</exception>
    public bool BeginAttempt(DateTimeOffset now)
    {
        EnsureNotSent();
        var previousUnfinished = Status == NotificationStatus.Sending;
        Attempts++;
        Status = NotificationStatus.Sending;
        LastAttemptOnUtc = now.UtcDateTime;
        return previousUnfinished;
    }

    /// <summary>The mail server accepted the message.</summary>
    /// <exception cref="DomainException">It was already sent, or no attempt was started.</exception>
    public void RecordSent(DateTimeOffset now)
    {
        EnsureSending();
        Status = NotificationStatus.Sent;
        SentOnUtc = now.UtcDateTime;
        LastError = null;
    }

    /// <summary>An attempt failed; the consumer will retry it (or dead-letter the event after its last attempt).</summary>
    /// <exception cref="DomainException">It was already sent, or no attempt was started.</exception>
    public void RecordFailure(string error, DateTimeOffset now)
    {
        EnsureSending();
        Status = NotificationStatus.Failed;
        LastAttemptOnUtc = now.UtcDateTime;
        LastError = string.IsNullOrWhiteSpace(error) ? "unknown error"
            : error.Length <= MaxErrorLength ? error : error[..MaxErrorLength];
    }

    private void EnsureSending()
    {
        EnsureNotSent();
        if (Status != NotificationStatus.Sending)
        {
            throw new DomainException("No send attempt was started.");
        }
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
