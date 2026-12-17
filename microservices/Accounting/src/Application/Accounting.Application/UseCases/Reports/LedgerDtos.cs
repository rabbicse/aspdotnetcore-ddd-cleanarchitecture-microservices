namespace Accounting.Application.UseCases.Reports;

public sealed record AccountDto(string Code, int Number, string Name, string Type, string NormalSide, string Description);

/// <param name="Balance">On the account's normal side (debits − credits for an asset, credits − debits for a liability).</param>
public sealed record AccountBalanceDto(
    string Code, int Number, string Name, string Type, string Currency, long Debits, long Credits, long Balance);

/// <param name="AsOf">Entries effective at or before this time; <see langword="null"/> = everything posted.</param>
public sealed record BalancesDto(DateTime? AsOf, IReadOnlyList<AccountBalanceDto> Accounts);

public sealed record CurrencyTotalsDto(string Currency, long Debits, long Credits, bool Balanced);

/// <param name="Balanced">Every currency's debits equal its credits.</param>
public sealed record TrialBalanceDto(
    DateTime? AsOf, IReadOnlyList<AccountBalanceDto> Accounts, IReadOnlyList<CurrencyTotalsDto> Totals, bool Balanced);

public sealed record JournalLineDto(int LineNumber, string AccountCode, string Side, long Amount, Guid? WalletId);

public sealed record JournalEntryDto(
    Guid Id,
    string Kind,
    Guid SourceId,
    string SourceEvent,
    Guid? SourceEventId,
    string Currency,
    long Amount,
    DateTime EffectiveAt,
    DateTime RecordedAt,
    string Description,
    string PostedBy,
    Guid? ReversesEntryId,
    Guid? ReversedByEntryId,
    IReadOnlyList<JournalLineDto> Lines);

public sealed record PagedDto<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total);

/// <summary>Filters of <c>GET /api/journal-entries</c>; every one optional.</summary>
public sealed record JournalEntryFilter(
    string? Kind = null,
    string? AccountCode = null,
    Guid? WalletId = null,
    Guid? SourceId = null,
    DateTime? From = null,
    DateTime? To = null,
    int Page = 1,
    int PageSize = 50);

/// <summary>Debit and credit totals of one account in one currency.</summary>
public sealed record AccountTotals(string AccountCode, string Currency, long Debits, long Credits);

/// <summary>A wallet's latest reported balance next to its sub-ledger (customer-wallets + customer-holds) at that time.</summary>
public sealed record WalletBalanceComparison(Guid WalletId, Guid TopUpId, DateTime AsOf, string Currency, long ReportedBalance, long LedgerBalance)
{
    public long Difference => LedgerBalance - ReportedBalance;
}

/// <summary>A transfer or withdrawal whose lines on one account do not net to zero.</summary>
/// <param name="Net">Credits − debits on the account for this source.</param>
public sealed record OpenItem(Guid SourceId, Guid? WalletId, string Currency, long Net, DateTime Since);

/// <summary>A payout the bank confirmed whose amount Accounting does not know yet (no withdrawal event from Wallet).</summary>
public sealed record UnsettledPayout(Guid WithdrawalId, Guid PayoutId, DateTime ConfirmedAt);

/// <summary>Payout and Wallet disagree about a withdrawal's outcome.</summary>
public sealed record OutcomeContradiction(Guid WithdrawalId, string Payout, string Wallet);

public sealed record WalletMismatchDto(
    Guid WalletId, Guid TopUpId, DateTime AsOf, string Currency, long ReportedBalance, long LedgerBalance, long Difference);

public sealed record WalletCheckDto(int WalletsChecked, IReadOnlyList<WalletMismatchDto> Mismatches);

public sealed record PayoutClearingItemDto(Guid WithdrawalId, string Currency, long Amount, string Status, DateTime Since);

public sealed record OpenHoldDto(Guid SourceId, Guid? WalletId, string Currency, long Amount, DateTime Since);

/// <summary>
/// The reconciliation report: is the ledger consistent with itself (trial balance), with Wallet (each wallet's
/// sub-ledger against the balance Wallet reported after its latest top-up), and are Wallet and Payout in step
/// (payout clearing, payouts waiting for their amount, contradicting outcomes)? Open holds are listed for ageing.
/// </summary>
/// <param name="Clean">No mismatch, no contradiction, trial balance balanced. Open holds and items in flight do not make
/// it unclean; they are timing, shown with their age.</param>
public sealed record ReconciliationDto(
    DateTime GeneratedAt,
    bool Clean,
    TrialBalanceDto TrialBalance,
    WalletCheckDto Wallets,
    IReadOnlyList<PayoutClearingItemDto> PayoutClearing,
    IReadOnlyList<UnsettledPayout> UnsettledPayouts,
    IReadOnlyList<OutcomeContradiction> Contradictions,
    IReadOnlyList<OpenHoldDto> OpenHolds);
