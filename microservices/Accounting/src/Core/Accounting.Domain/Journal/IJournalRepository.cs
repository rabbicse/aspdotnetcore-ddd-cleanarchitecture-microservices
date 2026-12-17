namespace Accounting.Domain.Journal;

/// <summary>
/// The journal's port. Append and read only: there is deliberately no update or delete (entries are immutable;
/// corrections are reversals). Changes are committed by the unit of work.
/// </summary>
public interface IJournalRepository
{
    /// <summary>Whether the entry of <paramref name="kind"/> about <paramref name="sourceId"/> is posted (the business key).</summary>
    Task<bool> ExistsAsync(string kind, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>The entry with its lines, untracked, or <see langword="null"/>.</summary>
    Task<JournalEntry?> FindAsync(Guid entryId, CancellationToken cancellationToken = default);

    /// <summary>The first entry of one of <paramref name="kinds"/> about <paramref name="sourceId"/>, untracked, or <see langword="null"/>.</summary>
    Task<JournalEntry?> FindBySourceAsync(Guid sourceId, IReadOnlyList<string> kinds, CancellationToken cancellationToken = default);

    void Add(JournalEntry entry);
}
