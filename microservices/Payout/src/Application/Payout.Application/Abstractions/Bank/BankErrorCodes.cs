namespace Payout.Application.Abstractions.Bank;

/// <summary>The bank's answers (topic <c>partners.bank-payment-results</c>, docs/events.md).</summary>
public enum BankOutcome
{
    /// <summary>Paid (<c>partners.bank-payment-accepted.v1</c>). Definitive for the idempotency key.</summary>
    Accepted,

    /// <summary>Refused for good (<c>partners.bank-payment-declined.v1</c>, e.g. <c>account-closed</c>). Definitive
    /// for the key; never retried.</summary>
    Declined,

    /// <summary>Not processed (<c>partners.bank-payment-unavailable.v1</c>, a 503): nothing was paid for that attempt.
    /// Retried later.</summary>
    Unavailable,
}

/// <summary>Error codes Payout records for failed attempts (<c>Payout.LastError</c>).</summary>
public static class BankErrorCodes
{
    /// <summary>No answer on <c>partners.bank-payment-results</c> within <c>Payout:Processor:BankTimeout</c>. The
    /// outcome is unknown (the bank may have paid): asked again with the same key, never failed.</summary>
    public const string Timeout = "timeout";

    /// <summary>The bank answered "try later" (503). Transient.</summary>
    public const string Unavailable = "unavailable";

    /// <summary>A permanent decline: the destination account is closed.</summary>
    public const string AccountClosed = "account-closed";
}
