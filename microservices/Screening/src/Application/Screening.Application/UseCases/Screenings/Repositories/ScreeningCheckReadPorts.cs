using Screening.Application.UseCases.Screenings.DTOs;
using Screening.Domain.ScreeningChecks;

namespace Screening.Application.UseCases.Screenings.Repositories;

/// <summary>
/// The read side's port: checks as <see cref="ScreeningCheckDto"/>s, never tracked, never with the name. The aggregate's
/// write port is the domain's <see cref="IScreeningCheckRepository"/>.
/// </summary>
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
