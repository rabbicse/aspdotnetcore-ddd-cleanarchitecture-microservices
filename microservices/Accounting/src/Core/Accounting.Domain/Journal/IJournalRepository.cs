namespace Accounting.Domain.Journal;

/// <summary>
/// The journal's port. Append and read only: there is deliberately no update or delete (entries are immutable;
/// corrections are reversals). Changes are committed by the unit of work.
/// </summary>
public interface IJournalRepository
{
    /// <summary>The entry with its lines, untracked, or <see langword="null"/>.</summary>
    Task<JournalEntry?> FindAsync(Guid entryId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Every saved entry about <paramref name="sourceId"/> (its business key's source: a top-up, transfer or withdrawal),
    /// with its lines, untracked, oldest first: what <see cref="PostingPolicy"/> and the settlement policy decide on.
    /// </summary>
    Task<IReadOnlyList<JournalEntry>> FindBySourceAsync(Guid sourceId, CancellationToken cancellationToken = default);

    void Add(JournalEntry entry);
}
