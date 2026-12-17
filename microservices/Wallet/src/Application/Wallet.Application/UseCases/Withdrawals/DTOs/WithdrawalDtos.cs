using Wallet.Domain.Withdrawals;

namespace Wallet.Application.UseCases.Withdrawals.DTOs;

/// <summary>A withdrawal was accepted (202): it waits for the payout. <c>GET /api/withdrawals/{withdrawalId}</c> shows where it stands.</summary>
public sealed record WithdrawalAcceptedResponse(Guid WithdrawalId, string Status);

/// <summary>A withdrawal: <c>GET /api/withdrawals/{withdrawalId}</c>. Status is <c>PayoutPending</c>, <c>Completed</c> or <c>Failed</c>.</summary>
public sealed record WithdrawalResponse(
    Guid WithdrawalId,
    Guid WalletId,
    long Amount,
    string Currency,
    string Status,
    string? FailureReason,
    DateTime CreatedOn,
    DateTime UpdatedOn)
{
    public static WithdrawalResponse From(Withdrawal withdrawal)
    {
        ArgumentNullException.ThrowIfNull(withdrawal);
        return new WithdrawalResponse(
            withdrawal.Id, withdrawal.WalletId, withdrawal.Amount.MinorUnits, withdrawal.Amount.Currency,
            withdrawal.Status.ToString(), withdrawal.FailureReason, withdrawal.CreatedOn, withdrawal.UpdatedOn);
    }
}
