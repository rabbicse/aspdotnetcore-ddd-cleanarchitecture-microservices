using Screening.Application.UseCases.Screenings.DTOs;
using Screening.Domain.ScreeningChecks;

namespace Screening.Application.UseCases.Screenings.Repositories;

/// <summary>The write side's port for <see cref="ScreeningCheck"/>: the aggregate, tracked for the unit of work.</summary>
public interface IScreeningCheckRepository
{
    /// <summary>Adds a new check; the unit of work saves it and stages its events in the outbox.</summary>
    void Add(ScreeningCheck check);

    /// <summary>The check that the event <paramref name="eventId"/> asked for, if there is one (idempotency).</summary>
    Task<ScreeningCheck?> FindBySourceEventAsync(Guid eventId, CancellationToken cancellationToken = default);

    /// <summary>The check of a transfer, if it was screened already. A transfer is screened once.</summary>
    Task<ScreeningCheck?> FindByTransferAsync(Guid transferId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The customer's latest customer check (the screening of the newest version of their details, by
    /// <see cref="ScreeningCheck.RequestedOnUtc"/>), or <see langword="null"/> if Screening has never screened them.
    /// </summary>
    Task<ScreeningCheck?> FindLatestForCustomerAsync(Guid customerId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The customer's customer checks that still hold a screened name, tracked (so <see cref="ScreeningCheck.ForgetName"/>
    /// is saved by the unit of work). Empty once they were erased.
    /// </summary>
    Task<IReadOnlyList<ScreeningCheck>> ListCustomerChecksHoldingNameAsync(Guid customerId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Erases the name of up to <paramref name="batchSize"/> checks screened before <paramref name="erasableBefore"/>
    /// that still hold one (<see cref="NameRetentionPolicy.IsDue"/>, applied as <see cref="ScreeningCheck.ForgetName"/>
    /// would: name set to null, <see cref="ScreeningCheck.NameErasedOnUtc"/> = <paramref name="now"/>), oldest first, in
    /// one statement that commits on its own. Returns how many it erased. Idempotent and safe to run on several
    /// replicas at once: a check whose name is already gone is never written again.
    /// </summary>
    Task<int> ForgetNamesScreenedBeforeAsync(DateTime erasableBefore, DateTime now, int batchSize, CancellationToken cancellationToken = default);
}

/// <summary>The read side's port: checks as <see cref="ScreeningCheckDto"/>s, never tracked, never with the name.</summary>
public interface IScreeningCheckReader
{
    Task<ScreeningCheckDto?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>The customer's checks (customer checks only), newest details version first, at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<ScreeningCheckDto>> ListForCustomerAsync(Guid customerId, int limit, CancellationToken cancellationToken = default);

    /// <summary>The transfer's checks (one, normally), newest first, at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<ScreeningCheckDto>> ListForTransferAsync(Guid transferId, int limit, CancellationToken cancellationToken = default);
}

/// <summary>
/// The checks search index (Elasticsearch, alias <c>screening-checks</c>), kept in step with <c>screening_checks</c> by
/// CDC: a read model for operators, eventually consistent (about a second behind).
/// </summary>
public interface IScreeningCheckSearch
{
    /// <summary>
    /// Checks matching <paramref name="query"/> (an id, a reason code, or a name, fuzzily), the outcome and the screening
    /// time window. A query that is empty lists by time, newest first. Results never carry the name.
    /// </summary>
    /// <exception cref="Sanctions.Repositories.SearchUnavailableException">The index cannot be reached.</exception>
    Task<ScreeningCheckSearchResults> SearchAsync(
        string? query, string? outcome, DateTime? fromUtc, DateTime? toUtc, int page, int pageSize, CancellationToken cancellationToken = default);
}
