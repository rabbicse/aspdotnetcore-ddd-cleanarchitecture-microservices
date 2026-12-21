using Accounting.Domain.Journal;
using Accounting.Domain.Settlements;
using Microsoft.EntityFrameworkCore;

namespace Accounting.Infrastructure.Persistence;

/// <summary>Appends and reads journal entries. Nothing here updates or deletes: there is no code path for it.</summary>
internal sealed class JournalRepository(AccountingDbContext dbContext) : IJournalRepository
{
    public Task<JournalEntry?> FindAsync(Guid entryId, CancellationToken cancellationToken = default) =>
        dbContext.JournalEntries.AsNoTracking().Include(entry => entry.Lines)
            .FirstOrDefaultAsync(entry => entry.Id == entryId, cancellationToken);

    /// <remarks>A handful of rows per source (a withdrawal has at most its hold, its end and its bank leg), on
    /// <c>ix_journal_entries_source_id</c>. Entries added to this unit of work but not saved are not included: the
    /// handler passes those to the policies itself.</remarks>
    public async Task<IReadOnlyList<JournalEntry>> FindBySourceAsync(Guid sourceId, CancellationToken cancellationToken = default) =>
        await dbContext.JournalEntries.AsNoTracking().Include(entry => entry.Lines)
            .Where(entry => entry.SourceId == sourceId)
            .OrderBy(entry => entry.RecordedAt)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public void Add(JournalEntry entry) => dbContext.JournalEntries.Add(entry);
}

internal sealed class SettlementRepository(AccountingDbContext dbContext) : ISettlementRepository
{
    public Task<PayoutOutcome?> FindPayoutOutcomeAsync(Guid withdrawalId, CancellationToken cancellationToken = default) =>
        dbContext.PayoutOutcomes.AsNoTracking().FirstOrDefaultAsync(outcome => outcome.Id == withdrawalId, cancellationToken);

    public void Add(PayoutOutcome outcome) => dbContext.PayoutOutcomes.Add(outcome);

    public Task<bool> BalanceReportExistsAsync(Guid topUpId, CancellationToken cancellationToken = default) =>
        dbContext.WalletBalanceReports.AnyAsync(report => report.Id == topUpId, cancellationToken);

    public void Add(WalletBalanceReport report) => dbContext.WalletBalanceReports.Add(report);
}
