using Accounting.Domain.Journal;
using Accounting.Domain.Settlements;
using Microsoft.EntityFrameworkCore;

namespace Accounting.Infrastructure.Persistence;

/// <summary>Appends and reads journal entries. Nothing here updates or deletes: there is no code path for it.</summary>
internal sealed class JournalRepository(AccountingDbContext dbContext) : IJournalRepository
{
    public Task<bool> ExistsAsync(string kind, Guid sourceId, CancellationToken cancellationToken = default)
    {
        // Entries added in this unit of work count too (one event can post two entries).
        if (dbContext.ChangeTracker.Entries<JournalEntry>().Any(e => e.Entity.Kind == kind && e.Entity.SourceId == sourceId))
        {
            return Task.FromResult(true);
        }

        return dbContext.JournalEntries.AnyAsync(entry => entry.Kind == kind && entry.SourceId == sourceId, cancellationToken);
    }

    public Task<JournalEntry?> FindAsync(Guid entryId, CancellationToken cancellationToken = default) =>
        dbContext.JournalEntries.AsNoTracking().Include(entry => entry.Lines)
            .FirstOrDefaultAsync(entry => entry.Id == entryId, cancellationToken);

    public Task<JournalEntry?> FindBySourceAsync(Guid sourceId, IReadOnlyList<string> kinds, CancellationToken cancellationToken = default) =>
        dbContext.JournalEntries.AsNoTracking()
            .Where(entry => entry.SourceId == sourceId && kinds.Contains(entry.Kind))
            .OrderBy(entry => entry.RecordedAt)
            .FirstOrDefaultAsync(cancellationToken);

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
