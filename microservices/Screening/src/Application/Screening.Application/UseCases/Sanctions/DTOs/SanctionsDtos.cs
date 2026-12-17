using Screening.Domain.Sanctions;

namespace Screening.Application.UseCases.Sanctions.DTOs;

/// <summary>A sanctions entry as the admin API returns it.</summary>
public sealed record SanctionsEntryDto(
    Guid Id,
    string FullName,
    IReadOnlyList<string> Aliases,
    string ListSource,
    string? Program,
    bool IsActive,
    DateTime AddedOnUtc,
    DateTime UpdatedOnUtc,
    DateTime? RemovedOnUtc,
    long Version)
{
    public static SanctionsEntryDto From(SanctionsEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new SanctionsEntryDto(
            entry.Id, entry.FullName, [.. entry.Aliases], entry.ListSource, entry.Program, entry.IsActive, entry.AddedOnUtc,
            entry.UpdatedOnUtc, entry.RemovedOnUtc, entry.Version);
    }
}

/// <summary>One hit of <c>GET /api/sanctions/search</c>: the entry and the search engine's relevance score.</summary>
public sealed record SanctionsSearchHit(SanctionsEntryDto Entry, double? Score);

/// <summary>The hits of a fuzzy lookup in the sanctions index, best first.</summary>
public sealed record SanctionsSearchResults(long Total, IReadOnlyList<SanctionsSearchHit> Hits);

/// <summary>
/// The sanctions list's fingerprint: how many entries (active or removed) and the sum of their versions. Every change
/// (add, update, remove) raises the sum, so the table and the search index hold the same list when both agree.
/// </summary>
public sealed record SanctionsListChecksum(long Count, long VersionSum);

/// <summary>Whether the sanctions index has caught up with the table.</summary>
public sealed record SanctionsIndexSync(SanctionsListChecksum Table, SanctionsListChecksum Index)
{
    public bool InSync => Table == Index;
}
