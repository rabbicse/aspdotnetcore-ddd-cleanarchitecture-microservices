namespace Payout.Application.UseCases.Payouts.DTOs;

/// <summary>
/// A payout as the read API shows it. The beneficiary reference is masked (last four characters only): the operator
/// needs to tell payouts apart, not to see where the money went.
/// </summary>
public sealed record PayoutDto(
    Guid PayoutId,
    Guid WithdrawalId,
    Guid WalletId,
    long Amount,
    string Currency,
    string BeneficiaryRef,
    string Status,
    int Attempts,
    DateTime? NextAttemptAt,
    string? BankReference,
    string? FailureReason,
    string? LastError,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? CompletedAt)
{
    /// <summary>Masks all but the last four characters (<c>FAIL-1234</c> → <c>*****1234</c>).</summary>
    public static string Mask(string beneficiaryRef)
    {
        ArgumentNullException.ThrowIfNull(beneficiaryRef);
        return beneficiaryRef.Length <= 4
            ? new string('*', beneficiaryRef.Length)
            : string.Concat(new string('*', beneficiaryRef.Length - 4), beneficiaryRef.AsSpan(beneficiaryRef.Length - 4));
    }
}
