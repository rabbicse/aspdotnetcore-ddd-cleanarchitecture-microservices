using Screening.Domain.ScreeningChecks;

namespace Screening.Application.UseCases.Screenings.DTOs;

/// <summary>
/// A screening check as the API returns it. Ids, outcome, amounts and times only: the screened name is personal data
/// and stays in the database.
/// </summary>
public sealed record ScreeningCheckDto(
    Guid Id,
    string Kind,
    string Status,
    string? ReasonCode,
    Guid? CustomerId,
    Guid? TransferId,
    Guid? SenderCustomerId,
    Guid? RecipientCustomerId,
    long? Amount,
    string? Currency,
    DateTime RequestedOnUtc,
    DateTime ScreenedOnUtc,
    Guid? MatchedSanctionsEntryId = null,
    double? MatchScore = null)
{
    public static ScreeningCheckDto From(ScreeningCheck check)
    {
        ArgumentNullException.ThrowIfNull(check);
        return new ScreeningCheckDto(
            check.Id, check.Kind.ToString(), check.Status.ToString(), check.ReasonCode, check.CustomerId, check.TransferId,
            check.SenderCustomerId, check.RecipientCustomerId, check.Amount, check.Currency, check.RequestedOnUtc,
            check.ScreenedOnUtc, check.MatchedSanctionsEntryId, check.MatchScore);
    }
}

/// <summary>A page of <c>GET /api/screenings/search</c>: checks (never a name), newest first unless a query ranks them.</summary>
public sealed record ScreeningCheckSearchResults(long Total, int Page, int PageSize, IReadOnlyList<ScreeningCheckDto> Items);

/// <summary>What a screening command did.</summary>
/// <param name="ScreeningId">The check (new, or the one found for a redelivered request).</param>
/// <param name="Status">Its outcome.</param>
/// <param name="ReasonCode">Why it was flagged, if it was.</param>
/// <param name="AlreadyScreened">
/// The request had been handled before (or a same or newer version of the customer was screened): nothing was
/// screened again. A transfer's stored result is re-sent unchanged; a customer's is not.
/// </param>
public sealed record ScreeningOutcome(Guid ScreeningId, ScreeningStatus Status, string? ReasonCode, bool AlreadyScreened)
{
    public static ScreeningOutcome From(ScreeningCheck check, bool alreadyScreened)
    {
        ArgumentNullException.ThrowIfNull(check);
        return new ScreeningOutcome(check.Id, check.Status, check.ReasonCode, alreadyScreened);
    }
}
