using Accounting.Application.UseCases.Reports;
using Accounting.Domain.Accounts;
using Accounting.Domain.Journal;
using Microsoft.EntityFrameworkCore;

namespace Accounting.Infrastructure.Persistence;

/// <summary>Reads the ledger without tracking. Balances, sub-ledgers and open items are sums over <c>journal_lines</c>.</summary>
internal sealed class AccountingQueries(AccountingDbContext dbContext) : IAccountingQueries
{
    public const int MaxPageSize = 200;

    public async Task<IReadOnlyList<AccountTotals>> AccountTotalsAsync(DateTime? asOf, CancellationToken cancellationToken)
    {
        var lines = dbContext.JournalLines.AsNoTracking();
        if (asOf is { } cutoff)
        {
            var utc = Utc(cutoff);
            lines = lines.Where(line => line.EffectiveAt <= utc);
        }

        var rows = await lines
            .GroupBy(line => new { line.AccountCode, line.Currency })
            .Select(group => new
            {
                group.Key.AccountCode,
                group.Key.Currency,
                Debits = group.Sum(line => line.Side == EntrySide.Debit ? line.Amount : 0L),
                Credits = group.Sum(line => line.Side == EntrySide.Credit ? line.Amount : 0L),
            })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return [.. rows.Select(row => new AccountTotals(row.AccountCode, row.Currency.Code, row.Debits, row.Credits))];
    }

    public async Task<JournalEntryDto?> GetEntryAsync(Guid entryId, CancellationToken cancellationToken)
    {
        var entry = await dbContext.JournalEntries.AsNoTracking().Include(e => e.Lines)
            .FirstOrDefaultAsync(e => e.Id == entryId, cancellationToken).ConfigureAwait(false);
        if (entry is null)
        {
            return null;
        }

        var reversals = await ReversalsOfAsync([entry.Id], cancellationToken).ConfigureAwait(false);
        return ToDto(entry, reversals);
    }

    public async Task<PagedDto<JournalEntryDto>> ListEntriesAsync(JournalEntryFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var page = Math.Max(1, filter.Page);
        var pageSize = Math.Clamp(filter.PageSize, 1, MaxPageSize);

        var entries = dbContext.JournalEntries.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(filter.Kind))
        {
            if (!EntryKind.TryParse(filter.Kind, out var kind))
            {
                return new PagedDto<JournalEntryDto>([], page, pageSize, 0); // no entry has an unknown kind
            }

            entries = entries.Where(entry => entry.Kind == kind);
        }

        if (filter.SourceId is { } sourceId)
        {
            entries = entries.Where(entry => entry.SourceId == sourceId || entry.Lines.Any(line => line.SourceId == sourceId));
        }

        if (!string.IsNullOrWhiteSpace(filter.AccountCode))
        {
            entries = entries.Where(entry => entry.Lines.Any(line => line.AccountCode == filter.AccountCode));
        }

        if (filter.WalletId is { } walletId)
        {
            entries = entries.Where(entry => entry.Lines.Any(line => line.WalletId == walletId));
        }

        if (filter.From is { } from)
        {
            var utc = Utc(from);
            entries = entries.Where(entry => entry.EffectiveAt >= utc);
        }

        if (filter.To is { } to)
        {
            var utc = Utc(to);
            entries = entries.Where(entry => entry.EffectiveAt <= utc);
        }

        var total = await entries.CountAsync(cancellationToken).ConfigureAwait(false);
        var items = await entries
            .OrderByDescending(entry => entry.EffectiveAt).ThenBy(entry => entry.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Include(entry => entry.Lines)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var reversals = await ReversalsOfAsync([.. items.Select(item => item.Id)], cancellationToken).ConfigureAwait(false);

        return new PagedDto<JournalEntryDto>([.. items.Select(item => ToDto(item, reversals))], page, pageSize, total);
    }

    public async Task<IReadOnlyList<WalletBalanceComparison>> CompareWalletBalancesAsync(CancellationToken cancellationToken)
    {
        var reports = dbContext.WalletBalanceReports.AsNoTracking();
        var rows = await reports
            .Where(report => !reports.Any(other => other.WalletId == report.WalletId && other.AsOf > report.AsOf))
            .Select(report => new
            {
                report.WalletId,
                report.Id,
                report.AsOf,
                report.Currency,
                report.Balance,
                // Only customer accounts carry a wallet id, so this is customer-wallets + customer-holds of the wallet.
                Ledger = dbContext.JournalLines
                    .Where(line => line.WalletId == report.WalletId && line.Currency == report.Currency && line.EffectiveAt <= report.AsOf)
                    .Sum(line => line.Side == EntrySide.Credit ? line.Amount : -line.Amount),
            })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return
        [
            .. rows
                .GroupBy(row => row.WalletId)
                .Select(group => group.First())
                .OrderBy(row => row.WalletId)
                .Select(row => new WalletBalanceComparison(row.WalletId, row.Id, row.AsOf, row.Currency.Code, row.Balance, row.Ledger)),
        ];
    }

    public async Task<IReadOnlyList<OpenItem>> OpenItemsAsync(string accountCode, int limit, CancellationToken cancellationToken)
    {
        var rows = await dbContext.JournalLines.AsNoTracking()
            .Where(line => line.AccountCode == accountCode)
            .GroupBy(line => new { line.SourceId, line.Currency })
            .Select(group => new
            {
                group.Key.SourceId,
                group.Key.Currency,
                Net = group.Sum(line => line.Side == EntrySide.Credit ? line.Amount : -line.Amount),
                Since = group.Min(line => line.EffectiveAt),
            })
            .Where(row => row.Net != 0)
            .OrderBy(row => row.Since)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var sourceIds = rows.Select(row => row.SourceId).ToList();
        var wallets = await dbContext.JournalLines.AsNoTracking()
            .Where(line => line.AccountCode == accountCode && line.WalletId != null && sourceIds.Contains(line.SourceId))
            .Select(line => new { line.SourceId, line.WalletId })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return
        [
            .. rows.Select(row => new OpenItem(
                row.SourceId,
                wallets.FirstOrDefault(wallet => wallet.SourceId == row.SourceId)?.WalletId,
                row.Currency.Code,
                row.Net,
                row.Since)),
        ];
    }

    public async Task<IReadOnlyList<UnsettledPayout>> UnsettledPayoutsAsync(int limit, CancellationToken cancellationToken)
    {
        var rows = await dbContext.PayoutOutcomes.AsNoTracking()
            .Where(outcome => outcome.Succeeded
                              && !dbContext.JournalEntries.Any(entry => entry.Kind == EntryKind.PayoutSettled && entry.SourceId == outcome.Id))
            .OrderBy(outcome => outcome.OccurredAt)
            .Take(limit)
            .Select(outcome => new { outcome.Id, outcome.PayoutId, outcome.OccurredAt })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(row => new UnsettledPayout(row.Id, row.PayoutId, row.OccurredAt))];
    }

    public async Task<IReadOnlyList<OutcomeContradiction>> OutcomeContradictionsAsync(int limit, CancellationToken cancellationToken)
    {
        var rows = await dbContext.PayoutOutcomes.AsNoTracking()
            .Where(outcome =>
                (!outcome.Succeeded && dbContext.JournalEntries.Any(entry =>
                    entry.Kind == EntryKind.WithdrawalCompleted && entry.SourceId == outcome.Id))
                || (outcome.Succeeded && dbContext.JournalEntries.Any(entry =>
                    entry.Kind == EntryKind.WithdrawalReleased && entry.SourceId == outcome.Id)))
            .OrderBy(outcome => outcome.OccurredAt)
            .Take(limit)
            .Select(outcome => new { outcome.Id, outcome.Succeeded })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return
        [
            .. rows.Select(row => row.Succeeded
                ? new OutcomeContradiction(row.Id, "succeeded", "failed")
                : new OutcomeContradiction(row.Id, "failed", "completed")),
        ];
    }

    private async Task<Dictionary<Guid, Guid>> ReversalsOfAsync(IReadOnlyList<Guid> entryIds, CancellationToken cancellationToken)
    {
        if (entryIds.Count == 0)
        {
            return [];
        }

        var ids = entryIds.ToList();
        var rows = await dbContext.JournalEntries.AsNoTracking()
            .Where(entry => entry.ReversesEntryId != null && ids.Contains(entry.ReversesEntryId.Value))
            .Select(entry => new { Original = entry.ReversesEntryId!.Value, entry.Id })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.ToDictionary(row => row.Original, row => row.Id);
    }

    private static JournalEntryDto ToDto(JournalEntry entry, Dictionary<Guid, Guid> reversals) => new(
        entry.Id,
        entry.Kind.Code,
        entry.SourceId,
        entry.SourceEvent,
        entry.SourceEventId,
        entry.Currency.Code,
        entry.Amount,
        entry.EffectiveAt,
        entry.RecordedAt,
        entry.Description,
        entry.PostedBy,
        entry.ReversesEntryId,
        reversals.TryGetValue(entry.Id, out var reversal) ? reversal : null,
        [.. entry.Lines.OrderBy(line => line.LineNumber)
            .Select(line => new JournalLineDto(line.LineNumber, line.AccountCode, line.Side.ToString(), line.Amount, line.WalletId))]);

    private static DateTime Utc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };
}
