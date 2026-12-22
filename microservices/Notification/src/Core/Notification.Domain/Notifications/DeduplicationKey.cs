using Notification.Domain.SeedWork;

namespace Notification.Domain.Notifications;

/// <summary>
/// What makes a notification one message: its <see cref="Template"/> and the business fact it tells about
/// (<see cref="Reference"/>: the wallet, top-up, transfer or withdrawal id; for a KYC rejection the customer and the
/// time of the rejection), never the Kafka event id. Written <c>{Template}:{reference}</c> (<see cref="Value"/>), for
/// example <c>TransferSent:{transferId}</c>; unique in the notifications log.
/// </summary>
/// <remarks>
/// The template is part of the key, and <see cref="CustomerNotification.Create"/> takes the notification's template
/// from it, so a key can never name another template than the notification it identifies.
/// </remarks>
public sealed record DeduplicationKey
{
    /// <summary>The longest stored key (<see cref="Value"/>), the column's length.</summary>
    public const int MaxLength = 200;

    /// <summary>
    /// The longest reference: <see cref="MaxLength"/> minus room for the longest template name and the separator.
    /// </summary>
    public const int MaxReferenceLength = 160;

    private const char Separator = ':';

    private DeduplicationKey(NotificationTemplate template, string reference)
    {
        Template = template;
        Reference = reference;
    }

    /// <summary>The template the key is for.</summary>
    public NotificationTemplate Template { get; }

    /// <summary>The business fact (for example the transfer id, <c>D</c> format).</summary>
    public string Reference { get; }

    /// <summary>The stored form: <c>{Template}:{reference}</c>.</summary>
    public string Value => $"{Template}{Separator}{Reference}";

    /// <summary>The key of <paramref name="template"/> about the business fact <paramref name="reference"/>.</summary>
    /// <exception cref="DomainException">
    /// The template is unknown, or the reference is missing or longer than <see cref="MaxReferenceLength"/>.
    /// </exception>
    public static DeduplicationKey Create(NotificationTemplate template, string reference)
    {
        if (!Enum.IsDefined(template))
        {
            throw new DomainException($"Unknown notification template {(int)template}.");
        }

        if (string.IsNullOrWhiteSpace(reference) || reference.Length > MaxReferenceLength)
        {
            throw new DomainException(
                $"A notification key needs a reference to the business fact (at most {MaxReferenceLength} characters).");
        }

        return new DeduplicationKey(template, reference);
    }

    /// <summary>
    /// Rebuilds a stored key (<see cref="Value"/>) without the rules: it was valid when it was written. Rows from before
    /// the business key (<c>{Template}:event:{SourceEventId}:{CustomerId}</c>) read back the same way.
    /// </summary>
    /// <exception cref="InvalidOperationException">The stored value does not start with a known template.</exception>
    internal static DeduplicationKey Restore(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var separator = value.IndexOf(Separator, StringComparison.Ordinal);
        if (separator <= 0
            || !Enum.TryParse<NotificationTemplate>(value[..separator], ignoreCase: false, out var template)
            || !Enum.IsDefined(template))
        {
            throw new InvalidOperationException("A stored notification key does not start with a known template.");
        }

        return new DeduplicationKey(template, value[(separator + 1)..]);
    }

    public override string ToString() => Value;
}
