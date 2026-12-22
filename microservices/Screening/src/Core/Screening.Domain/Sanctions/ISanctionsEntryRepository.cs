namespace Screening.Domain.Sanctions;

/// <summary>
/// The write side's port for <see cref="SanctionsEntry"/> (table <c>sanctions_entries</c>, the source of truth):
/// aggregates only. Lists and the fingerprint are Screening.Application's <c>ISanctionsEntryReader</c>.
/// </summary>
public interface ISanctionsEntryRepository
{
    void Add(SanctionsEntry entry);

    /// <summary>The entry, tracked, or null.</summary>
    Task<SanctionsEntry?> FindAsync(Guid id, CancellationToken cancellationToken = default);
}
