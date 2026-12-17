namespace Storyline.EndToEndTests;

// The parts of each service's responses that the storyline reads. Each service's HTTP contract is its docs/api.md
// (Wallet) or its README (Screening, Payout, message sandbox).

public sealed record CustomerDto(Guid Id, string Status);

public sealed record WalletDto(Guid WalletId, Guid CustomerId, long Balance, long AvailableBalance, string Currency);

public sealed record TopUpDto(Guid TopUpId, Guid WalletId, long Amount, long Balance, long AvailableBalance);

public sealed record TransferDto(Guid TransferId, Guid FromWalletId, Guid ToWalletId, long Amount, string Status, string? RejectionReason);

public sealed record WithdrawalDto(Guid WithdrawalId, Guid WalletId, long Amount, string Status, string? FailureReason);

public sealed record LedgerEntryDto(Guid EntryId, Guid PostingId, string Kind, long Amount);

public sealed record ScreeningCheckDto(Guid Id, string Kind, string Status, string? ReasonCode, Guid? CustomerId, Guid? TransferId);

public sealed record PayoutDto(
    Guid PayoutId, Guid WithdrawalId, Guid WalletId, long Amount, string BeneficiaryRef, string Status, int Attempts, string? FailureReason);

public sealed record MessageDto(string Id, string Channel, IReadOnlyList<string> To, string Subject, string Text);

public sealed record MessageListDto(IReadOnlyList<MessageDto> Items);
