using Screening.Domain.Sanctions;
using Screening.Domain.ScreeningChecks.Events;
using Screening.Domain.SeedWork;

namespace Screening.Domain.ScreeningChecks;

/// <summary>
/// One screening: of a customer's name (onboarding, or after their details changed) or of a transfer. The check is
/// decided when it is created, so it is born <see cref="ScreeningStatus.Cleared"/> or <see cref="ScreeningStatus.Flagged"/>
/// and never changes its outcome; a customer whose details change gets a new check. It raises one event, which leaves
/// the service as <c>screening.customer-*</c> or <c>screening.transfer-*</c>.
/// </summary>
/// <remarks>
/// <para>
/// It remembers the event that asked for it (<see cref="SourceEventId"/>), so a redelivered request is recognised.
/// A customer check also remembers which version of the customer's details it screened: <see cref="RequestedOnUtc"/>,
/// the <c>occurred-on</c> of KYC's created/updated event, which is the moment KYC changed the details. One check per
/// customer and version (a unique index), and never a check of a version older than the newest one screened.
/// </para>
/// <para>
/// Its result leaves the service under a stable event id: the check's own <see cref="Id"/>. <see cref="ResendResult"/>
/// raises the same result again (same id, outcome and time), so a requester that lost the first answer gets it again
/// and one that did not drops it as a duplicate.
/// </para>
/// Personal data: only <see cref="ScreenedName"/> (customer checks), which <see cref="ForgetName"/> erases.
/// </remarks>
public sealed class ScreeningCheck : AggregateRoot<Guid>
{
    /// <summary>Required by EF Core.</summary>
    private ScreeningCheck() { }

    private ScreeningCheck(Guid id, ScreeningKind kind, Guid sourceEventId, DateTime requestedOnUtc, DateTime screenedOnUtc)
        : base(id)
    {
        if (id == Guid.Empty)
        {
            throw new DomainException("A screening check needs an id.");
        }

        if (sourceEventId == Guid.Empty)
        {
            throw new DomainException("A screening check needs the id of the event that requested it.");
        }

        Kind = kind;
        SourceEventId = sourceEventId;
        RequestedOnUtc = DetailsVersion(requestedOnUtc);
        ScreenedOnUtc = AsUtc(screenedOnUtc);
    }

    public ScreeningKind Kind { get; private set; }

    public ScreeningStatus Status { get; private set; }

    /// <summary>Why it was flagged (<see cref="ReasonCodes"/>); <see langword="null"/> when cleared.</summary>
    public string? ReasonCode { get; private set; }

    /// <summary>The customer screened (customer checks only).</summary>
    public Guid? CustomerId { get; private set; }

    /// <summary>The normalised name that was screened (customer checks only; erased by <see cref="ForgetName"/>).</summary>
    public string? ScreenedName { get; private set; }

    /// <summary>
    /// The sanctions entry the customer's name matched (flagged customer checks only): an id of the list, never a name.
    /// </summary>
    public Guid? MatchedSanctionsEntryId { get; private set; }

    /// <summary>How close the name came to <see cref="MatchedSanctionsEntryId"/> (<see cref="SanctionsMatchRule"/>; 1 = exact).</summary>
    public double? MatchScore { get; private set; }

    /// <summary>The transfer screened (transfer checks only).</summary>
    public Guid? TransferId { get; private set; }

    public Guid? SenderCustomerId { get; private set; }

    public Guid? RecipientCustomerId { get; private set; }

    /// <summary>The transfer's amount in minor units (transfer checks only).</summary>
    public long? Amount { get; private set; }

    public string? Currency { get; private set; }

    /// <summary>The <c>event-id</c> of the message that asked for this check.</summary>
    public Guid SourceEventId { get; private set; }

    /// <summary>
    /// When the requesting fact happened (its <c>occurred-on</c>), to the microsecond. For a customer check this is the
    /// version of the customer's details it screened.
    /// </summary>
    public DateTime RequestedOnUtc { get; private set; }

    /// <summary>When Screening decided.</summary>
    public DateTime ScreenedOnUtc { get; private set; }

    /// <summary>When <see cref="ScreenedName"/> was erased, if it was.</summary>
    public DateTime? NameErasedOnUtc { get; private set; }

    public bool IsFlagged => Status == ScreeningStatus.Flagged;

    /// <summary>
    /// Screens a customer's name (cases 1–2) against the sanctions entries the search index offered as
    /// <paramref name="candidates"/>: <see cref="SanctionsMatchRule"/> decides, so the outcome never depends on how the
    /// search engine scored them. A match flags the check (<see cref="ReasonCodes.SanctionsMatch"/>) and records the
    /// entry and the score.
    /// </summary>
    /// <exception cref="DomainException">The customer id is empty.</exception>
    public static ScreeningCheck ScreenCustomer(
        Guid id,
        Guid customerId,
        ScreenedName name,
        IEnumerable<SanctionsCandidate> candidates,
        Guid sourceEventId,
        DateTime requestedOnUtc,
        DateTime now)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(candidates);
        if (customerId == Guid.Empty)
        {
            throw new DomainException("A customer screening needs the customer's id.");
        }

        var check = new ScreeningCheck(id, ScreeningKind.Customer, sourceEventId, requestedOnUtc, now)
        {
            CustomerId = customerId,
            ScreenedName = name.Value,
        };
        var match = SanctionsMatchRule.BestMatch(name, candidates);
        check.Decide(match is null ? null : ReasonCodes.SanctionsMatch);
        check.MatchedSanctionsEntryId = match?.EntryId;
        check.MatchScore = match is null ? null : Math.Round(match.Score, 4);
        check.AddDomainEvent(new CustomerScreenedDomainEvent(check.Id, customerId, check.Status, check.ReasonCode, now));
        return check;
    }

    /// <summary>
    /// Screens a transfer (cases 4–5) with <see cref="TransferRules"/>. Whether the sender and the recipient were flagged
    /// at onboarding comes from their latest customer checks, which the caller looks up.
    /// </summary>
    /// <exception cref="DomainException">An id is empty, the amount is not positive or the currency is not BDT.</exception>
    public static ScreeningCheck ScreenTransfer(
        Guid id,
        Guid transferId,
        Guid senderCustomerId,
        Guid recipientCustomerId,
        long amount,
        string currency,
        bool senderFlagged,
        bool recipientFlagged,
        Guid sourceEventId,
        DateTime requestedOnUtc,
        DateTime now)
    {
        if (transferId == Guid.Empty || senderCustomerId == Guid.Empty || recipientCustomerId == Guid.Empty)
        {
            throw new DomainException("A transfer screening needs the transfer's, the sender's and the recipient's ids.");
        }

        if (amount <= 0)
        {
            throw new DomainException("A transfer's amount must be positive.");
        }

        if (!string.Equals(currency, TransferRules.Currency, StringComparison.Ordinal))
        {
            throw new DomainException($"Only {TransferRules.Currency} transfers can be screened.");
        }

        var check = new ScreeningCheck(id, ScreeningKind.Transfer, sourceEventId, requestedOnUtc, now)
        {
            TransferId = transferId,
            SenderCustomerId = senderCustomerId,
            RecipientCustomerId = recipientCustomerId,
            Amount = amount,
            Currency = currency,
        };
        check.Decide(TransferRules.Evaluate(amount, senderFlagged, recipientFlagged));
        check.AddDomainEvent(new TransferScreenedDomainEvent(check.Id, transferId, check.Status, check.ReasonCode, now));
        return check;
    }

    /// <summary>
    /// Raises this check's result again, unchanged: same screening id (the event id it is published under), outcome,
    /// reason code and time. For a requester asking again about something already screened (a transfer is screened
    /// once). Changes no state.
    /// </summary>
    public void ResendResult()
    {
        AddDomainEvent(Kind == ScreeningKind.Transfer
            ? new TransferScreenedDomainEvent(Id, TransferId!.Value, Status, ReasonCode, ScreenedOnUtc)
            : new CustomerScreenedDomainEvent(Id, CustomerId!.Value, Status, ReasonCode, ScreenedOnUtc));
    }

    /// <summary>
    /// Whether this customer check screened the same or a newer version of the customer's details than the one KYC
    /// changed at <paramref name="requestedOnUtc"/>: if so, screening that version would duplicate this check or
    /// contradict it with an older name.
    /// </summary>
    public bool CoversDetailsOf(DateTime requestedOnUtc) =>
        Kind == ScreeningKind.Customer && RequestedOnUtc >= DetailsVersion(requestedOnUtc);

    /// <summary>
    /// A requesting event's time as stored: UTC, cut to the microsecond (PostgreSQL's precision), so a version read
    /// back from the database compares equal to the same version arriving in an event.
    /// </summary>
    public static DateTime DetailsVersion(DateTime requestedOnUtc)
    {
        var utc = AsUtc(requestedOnUtc);
        return new DateTime(utc.Ticks - (utc.Ticks % 10), DateTimeKind.Utc);
    }

    /// <summary>
    /// Erases the screened name (retention, <see cref="NameRetentionPolicy"/>): the name becomes <see langword="null"/>
    /// and <see cref="NameErasedOnUtc"/> records when. The outcome, reason code, ids, times, matched entry and score stay,
    /// so transfer screening still knows a customer was flagged. Does nothing on a transfer check or a name already
    /// erased. Raises no event (nothing outside Screening holds the name; the search index follows the row through CDC).
    /// </summary>
    public void ForgetName(DateTime now)
    {
        if (ScreenedName is null)
        {
            return;
        }

        ScreenedName = null;
        NameErasedOnUtc = now;
    }

    protected override Guid GenerateNewId() => Guid.CreateVersion7();

    // Times from another service's payload may arrive without a kind; the database stores UTC only.
    private static DateTime AsUtc(DateTime time) => time.Kind switch
    {
        DateTimeKind.Utc => time,
        DateTimeKind.Local => time.ToUniversalTime(),
        _ => DateTime.SpecifyKind(time, DateTimeKind.Utc),
    };

    private void Decide(string? reasonCode)
    {
        Status = reasonCode is null ? ScreeningStatus.Cleared : ScreeningStatus.Flagged;
        ReasonCode = reasonCode;
    }
}
