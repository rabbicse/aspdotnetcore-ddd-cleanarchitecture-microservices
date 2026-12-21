using Payout.Domain.Payouts;

namespace Payout.Application.Abstractions.Bank;

// The bank's answers themselves (accepted, declined, unavailable) are the domain's BankOutcome: the aggregate decides
// what each one does (Payout.ApplyBankAnswer).

/// <summary>Error codes Payout records for failed attempts (<c>Payout.LastError</c>).</summary>
public static class BankErrorCodes
{
    /// <summary>No answer on <c>partners.bank-payment-results</c> within <c>Payout:Processor:BankTimeout</c>. The
    /// outcome is unknown (the bank may have paid): asked again with the same key, never failed.</summary>
    public const string Timeout = PayoutErrorCodes.Timeout;

    /// <summary>The bank answered "try later" (503). Transient.</summary>
    public const string Unavailable = "unavailable";

    /// <summary>A permanent decline: the destination account is closed.</summary>
    public const string AccountClosed = "account-closed";
}
