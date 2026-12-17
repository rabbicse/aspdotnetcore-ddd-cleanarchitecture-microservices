using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Screening.Application.UseCases.Sanctions.DTOs;
using Screening.Application.UseCases.Sanctions.Repositories;
using Screening.Application.UseCases.Screenings.DTOs;
using Screening.Application.UseCases.Screenings.Repositories;
using Screening.Domain.Sanctions;
using Screening.Domain.ScreeningChecks;
using Screening.Infrastructure.Persistence;

namespace Screening.Tests.Shared;

/// <summary>
/// Stand-ins for the Elasticsearch read model in the in-process host tests: a perfectly synced "index" that reads the
/// test database directly. Customer screening gets every active entry as a candidate (the domain rule decides), so
/// the hosts' wiring is tested without Elasticsearch; the real index is covered by the Testcontainers tests.
/// </summary>
public sealed class DatabaseSanctionsMatcher(IServiceScopeFactory scopes) : ISanctionsMatcher
{
    /// <summary>Set to make every call fail as if Elasticsearch were down.</summary>
    public bool Unavailable { get; set; }

    /// <summary>Entries the "index" has not caught up with yet (subtracted from the fingerprint).</summary>
    public int Lag { get; set; }

    public async Task<IReadOnlyList<SanctionsCandidate>> FindCandidatesAsync(ScreenedName name, CancellationToken cancellationToken = default)
    {
        ThrowIfUnavailable();
        await using var scope = scopes.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<ScreeningDbContext>().Set<SanctionsEntry>().AsNoTracking()
            .Where(entry => entry.IsActive).ToListAsync(cancellationToken);
        return [.. entries.Select(entry => entry.ToCandidate())];
    }

    public async Task<SanctionsListChecksum> GetChecksumAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfUnavailable();
        await using var scope = scopes.CreateAsyncScope();
        var table = await scope.ServiceProvider.GetRequiredService<ISanctionsEntryRepository>().GetChecksumAsync(cancellationToken);
        return new SanctionsListChecksum(table.Count - Lag, table.VersionSum - Lag);
    }

    public async Task<SanctionsSearchResults> SearchAsync(string query, bool includeRemoved, int limit, CancellationToken cancellationToken = default)
    {
        ThrowIfUnavailable();
        var words = ScreenedName.Normalise(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        await using var scope = scopes.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<ScreeningDbContext>().Set<SanctionsEntry>().AsNoTracking()
            .Where(entry => includeRemoved || entry.IsActive).ToListAsync(cancellationToken);
        var hits = entries
            .Where(entry => words.Any(word => entry.NormalisedName.Contains(word, StringComparison.Ordinal)))
            .Take(limit)
            .Select(entry => new SanctionsSearchHit(SanctionsEntryDto.From(entry), 1.0))
            .ToList();
        return new SanctionsSearchResults(hits.Count, hits);
    }

    private void ThrowIfUnavailable()
    {
        if (Unavailable)
        {
            throw new SearchUnavailableException("The test index is switched off.");
        }
    }
}

/// <summary>The checks "index": the test database's checks, filtered like the real query (ids, reason code, outcome, time).</summary>
public sealed class DatabaseScreeningCheckSearch(IServiceScopeFactory scopes) : IScreeningCheckSearch
{
    public async Task<ScreeningCheckSearchResults> SearchAsync(
        string? query, string? outcome, DateTime? fromUtc, DateTime? toUtc, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var checks = (await scope.ServiceProvider.GetRequiredService<ScreeningDbContext>().Set<ScreeningCheck>().AsNoTracking()
                .ToListAsync(cancellationToken))
            .Where(check => outcome is null || check.Status.ToString() == outcome)
            .Where(check => fromUtc is null || check.ScreenedOnUtc >= fromUtc)
            .Where(check => toUtc is null || check.ScreenedOnUtc <= toUtc)
            .Where(check => query is null
                || check.ReasonCode == query
                || (Guid.TryParse(query, out var id) && (check.Id == id || check.CustomerId == id || check.TransferId == id))
                || (check.ScreenedName?.Contains(ScreenedName.Normalise(query), StringComparison.Ordinal) ?? false))
            .OrderByDescending(check => check.ScreenedOnUtc)
            .ToList();
        return new ScreeningCheckSearchResults(
            checks.Count, page, pageSize, [.. checks.Skip((page - 1) * pageSize).Take(pageSize).Select(ScreeningCheckDto.From)]);
    }
}
