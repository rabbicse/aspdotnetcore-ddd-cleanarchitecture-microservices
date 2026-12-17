namespace Payout.Application.Abstractions.Bank;

/// <summary>A payout order sent to the bank.</summary>
/// <param name="IdempotencyKey">The payout id. The bank pays one key at most once and answers a repeated call with the
/// first answer, so retrying after a timeout never pays twice.</param>
/// <param name="Amount">Minor units.</param>
/// <param name="Currency">ISO 4217 code.</param>
/// <param name="BeneficiaryRef">Opaque reference to the destination.</param>
public sealed record BankPayoutRequest(Guid IdempotencyKey, long Amount, string Currency, string BeneficiaryRef);

/// <summary>How the bank answered.</summary>
public enum BankOutcome
{
    /// <summary>Paid; <see cref="BankPayoutResponse.BankReference"/> identifies the transfer.</summary>
    Accepted,

    /// <summary>Refused for good (<see cref="BankPayoutResponse.Code"/>, e.g. <c>account-closed</c>). Do not retry.</summary>
    Declined,

    /// <summary>Not processed (HTTP 503 and the like): definitively nothing was paid. Retry later.</summary>
    Unavailable,
}

/// <summary>The bank's answer to a <see cref="BankPayoutRequest"/>.</summary>
public sealed record BankPayoutResponse(BankOutcome Outcome, string? BankReference = null, string? Code = null)
{
    public static BankPayoutResponse Accepted(string bankReference) => new(BankOutcome.Accepted, bankReference);

    public static BankPayoutResponse Declined(string code) => new(BankOutcome.Declined, Code: code);

    public static BankPayoutResponse Unavailable(string code = BankErrorCodes.Unavailable) => new(BankOutcome.Unavailable, Code: code);
}

/// <summary>Error codes Payout records for failed attempts (<c>Payout.LastError</c>).</summary>
public static class BankErrorCodes
{
    /// <summary>The bank did not answer within <c>Payout:Processor:BankTimeout</c>. The outcome is unknown (the bank
    /// may have paid): retried with the same key, never failed.</summary>
    public const string Timeout = "timeout";

    /// <summary>The bank answered "try later" (503). Transient.</summary>
    public const string Unavailable = "unavailable";

    /// <summary>The call failed in an unexpected way (connection reset, a bug). The outcome is unknown, as for
    /// <see cref="Timeout"/>.</summary>
    public const string Error = "error";

    /// <summary>A permanent decline: the destination account is closed.</summary>
    public const string AccountClosed = "account-closed";
}

/// <summary>
/// The bank, Payout's unreliable partner. Implementations must honour the idempotency key durably (a repeated key gets
/// the first definitive answer again, across restarts) and the cancellation token; a timeout is the caller's (the
/// processor cancels the call), and a timeout or any exception leaves the outcome unknown, so the caller asks again
/// with the same key.
/// </summary>
public interface IBankClient
{
    Task<BankPayoutResponse> PayAsync(BankPayoutRequest request, CancellationToken cancellationToken);
}
