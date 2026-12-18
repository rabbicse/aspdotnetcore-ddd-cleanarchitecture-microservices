namespace Storyline.EndToEndTests;

// The parts of each service's responses that the storyline reads. Each service's HTTP contract is its docs/api.md
// (Wallet) or its README (Screening, Payout, message sandbox).

public sealed record CustomerDto(Guid Id, string Status);

public sealed record WalletDto(Guid WalletId, Guid CustomerId, long Balance, long AvailableBalance, string Currency);

/// <summary>The 202 answer to <c>POST /api/wallets/{id}/top-ups</c>: the top-up is Pending until the card gateway answers.</summary>
public sealed record TopUpAcceptedDto(Guid TopUpId, string Status);

/// <summary><c>GET /api/top-ups/{id}</c>: Pending, Completed or Declined.</summary>
public sealed record TopUpDto(Guid TopUpId, Guid WalletId, long Amount, string Status, string? DeclineReason);

public sealed record TransferDto(Guid TransferId, Guid FromWalletId, Guid ToWalletId, long Amount, string Status, string? RejectionReason);

public sealed record WithdrawalDto(Guid WithdrawalId, Guid WalletId, long Amount, string Status, string? FailureReason);

public sealed record LedgerEntryDto(Guid EntryId, Guid PostingId, string Kind, long Amount);

public sealed record ScreeningCheckDto(Guid Id, string Kind, string Status, string? ReasonCode, Guid? CustomerId, Guid? TransferId);

public sealed record PayoutDto(
    Guid PayoutId, Guid WithdrawalId, Guid WalletId, long Amount, string BeneficiaryRef, string Status, int Attempts, string? FailureReason);

public sealed record MessageDto(string Id, string Channel, IReadOnlyList<string> To, string Subject, string Text);

public sealed record MessageListDto(IReadOnlyList<MessageDto> Items);

// ---- Accounting (only the fields the storyline checks) ----

public sealed record JournalLineDto(int LineNumber, string AccountCode, string Side, long Amount, Guid? WalletId);

public sealed record JournalEntryDto(Guid Id, Guid SourceId, string Kind, string Currency, long Amount, IReadOnlyList<JournalLineDto> Lines);

public sealed record JournalEntryPageDto(IReadOnlyList<JournalEntryDto> Items, int Total);

public sealed record CurrencyTotalsDto(string Currency, long Debits, long Credits, bool Balanced);

public sealed record TrialBalanceDto(IReadOnlyList<CurrencyTotalsDto> Totals, bool Balanced);

public sealed record WalletMismatchDto(Guid WalletId, long ReportedBalance, long LedgerBalance, long Difference);

public sealed record WalletCheckDto(int WalletsChecked, IReadOnlyList<WalletMismatchDto> Mismatches);

public sealed record ReconciliationDto(TrialBalanceDto TrialBalance, WalletCheckDto Wallets);
