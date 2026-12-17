namespace Accounting.Application.UseCases.Reports;

/// <summary>The read side's port: Accounting reads its own tables, without tracking.</summary>
public interface IAccountingQueries
{
    /// <summary>Debit and credit totals per account and currency of the entries effective at or before <paramref name="asOf"/>.</summary>
    Task<IReadOnlyList<AccountTotals>> AccountTotalsAsync(DateTime? asOf, CancellationToken cancellationToken);

    Task<JournalEntryDto?> GetEntryAsync(Guid entryId, CancellationToken cancellationToken);

    Task<PagedDto<JournalEntryDto>> ListEntriesAsync(JournalEntryFilter filter, CancellationToken cancellationToken);

    /// <summary>Every wallet's latest reported balance and its sub-ledger as of that report.</summary>
    Task<IReadOnlyList<WalletBalanceComparison>> CompareWalletBalancesAsync(CancellationToken cancellationToken);

    /// <summary>The sources (transfer, withdrawal) whose lines on <paramref name="accountCode"/> do not net to zero, oldest first.</summary>
    Task<IReadOnlyList<OpenItem>> OpenItemsAsync(string accountCode, int limit, CancellationToken cancellationToken);

    Task<IReadOnlyList<UnsettledPayout>> UnsettledPayoutsAsync(int limit, CancellationToken cancellationToken);

    Task<IReadOnlyList<OutcomeContradiction>> OutcomeContradictionsAsync(int limit, CancellationToken cancellationToken);
}
