namespace KYC.Analytics.ClickHouse.Infrastructure.Feed;

/// <summary>
/// One row of the <c>kyc_customer_events</c> fact table. It carries no personal data: no name, no date of birth (only
/// an age band), no street or city (only the country), no rejection reason.
/// </summary>
/// <param name="Country">The address's country, or empty when unknown or not carried by the event.</param>
/// <param name="AgeBand">See <see cref="Feed.AgeBand"/>; empty when not carried by the event.</param>
public sealed record KycEventRow(
    Guid EventId,
    Guid CustomerId,
    string EventType,
    string Status,
    string Country,
    string AgeBand,
    DateTime OccurredOn);

/// <summary>The values of <see cref="KycEventRow.EventType"/>.</summary>
public static class KycEventTypes
{
    public const string Created = nameof(Created);
    public const string Updated = nameof(Updated);
    public const string Verified = nameof(Verified);
    public const string Rejected = nameof(Rejected);
    public const string Deleted = nameof(Deleted);
}
