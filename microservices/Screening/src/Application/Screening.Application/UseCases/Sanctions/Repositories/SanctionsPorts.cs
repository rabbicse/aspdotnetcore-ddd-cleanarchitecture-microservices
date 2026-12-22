using Screening.Application.UseCases.Sanctions.DTOs;
using Screening.Domain.Sanctions;
using Screening.Domain.ScreeningChecks;

namespace Screening.Application.UseCases.Sanctions.Repositories;

/// <summary>
/// The read side's port for the sanctions list (table <c>sanctions_entries</c>): entries as <see cref="SanctionsEntryDto"/>s,
/// never tracked, and the table's fingerprint. The aggregate's write port is the domain's
/// <see cref="ISanctionsEntryRepository"/>.
/// </summary>
public interface ISanctionsEntryReader
{
    /// <summary>One entry (active or removed), or null.</summary>
    Task<SanctionsEntryDto?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Entries by full name, at most <paramref name="limit"/>; removed ones only when asked.</summary>
    Task<IReadOnlyList<SanctionsEntryDto>> ListAsync(bool includeRemoved, int limit, CancellationToken cancellationToken = default);

    /// <summary>The table's fingerprint (every row, active or removed).</summary>
    Task<SanctionsListChecksum> GetChecksumAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// The sanctions index (Elasticsearch, alias <c>screening-sanctions</c>), kept in step with the table by CDC. Customer
/// screening asks it for candidates; the domain (<see cref="SanctionsMatchRule"/>) decides.
/// </summary>
public interface ISanctionsMatcher
{
    /// <summary>
    /// Active entries whose full name or an alias is close to <paramref name="name"/> (fuzzy, accents and case folded),
    /// at most a few dozen, best first. Recall, not a decision.
    /// </summary>
    /// <exception cref="SearchUnavailableException">The index cannot be reached or answered with an error.</exception>
    Task<IReadOnlyList<SanctionsCandidate>> FindCandidatesAsync(ScreenedName name, CancellationToken cancellationToken = default);

    /// <summary>The index's fingerprint, comparable with <see cref="ISanctionsEntryReader.GetChecksumAsync"/>.</summary>
    /// <exception cref="SearchUnavailableException">The index cannot be reached.</exception>
    Task<SanctionsListChecksum> GetChecksumAsync(CancellationToken cancellationToken = default);

    /// <summary>Fuzzy lookup for operators (<c>GET /api/sanctions/search</c>).</summary>
    /// <exception cref="SearchUnavailableException">The index cannot be reached.</exception>
    Task<SanctionsSearchResults> SearchAsync(string query, bool includeRemoved, int limit, CancellationToken cancellationToken = default);
}

/// <summary>A search index (sanctions or checks) could not be searched: Elasticsearch down or failing. Nothing was decided.</summary>
public sealed class SearchUnavailableException : Exception
{
    public SearchUnavailableException() { }

    public SearchUnavailableException(string message) : base(message) { }

    public SearchUnavailableException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>
/// The sanctions index has not caught up with the table yet (startup snapshot still running, or a change not indexed
/// yet), so screening now could miss an entry. Nothing was decided; the consumer retries the message.
/// </summary>
public sealed class SanctionsIndexNotReadyException : Exception
{
    public SanctionsIndexNotReadyException() { }

    public SanctionsIndexNotReadyException(string message) : base(message) { }

    public SanctionsIndexNotReadyException(string message, Exception innerException) : base(message, innerException) { }
}
