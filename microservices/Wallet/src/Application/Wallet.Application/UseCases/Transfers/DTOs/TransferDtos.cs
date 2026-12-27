using Wallet.Domain.Transfers;

namespace Wallet.Application.UseCases.Transfers.DTOs;

/// <summary>A transfer was accepted (202): it waits for screening. <c>GET /api/transfers/{transferId}</c> shows where it stands.</summary>
public sealed record TransferAcceptedResponse(Guid TransferId, string Status);

/// <summary>A transfer: <c>GET /api/transfers/{transferId}</c>. Status is <c>Screening</c>, <c>Completed</c> or <c>Rejected</c>.</summary>
public sealed record TransferResponse(
    Guid TransferId,
    Guid FromWalletId,
    Guid ToWalletId,
    long Amount,
    string Currency,
    string Status,
    string? RejectionReason,
    DateTime CreatedOn,
    DateTime UpdatedOn)
{
    public static TransferResponse From(Transfer transfer)
    {
        ArgumentNullException.ThrowIfNull(transfer);
        return new TransferResponse(
            transfer.Id, transfer.FromWalletId, transfer.ToWalletId, transfer.Amount.MinorUnits, transfer.Amount.Currency,
            transfer.Status.ToString(), transfer.RejectionReason, transfer.CreatedOn, transfer.UpdatedOn);
    }

    /// <summary>
    /// A received transfer, as the recipient's shard knows it: <c>Completed</c> when its wallet was credited,
    /// <c>Rejected</c> (with the refusal reason) when it could not receive it. The sender's transfer lives on the
    /// sender's shard, so the times are the receipt's: when the money reached (or was refused by) this wallet.
    /// </summary>
    public static TransferResponse FromReceipt(TransferReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        var credited = receipt.Status == TransferReceiptStatus.Credited;
        return new TransferResponse(
            receipt.TransferId, receipt.SenderWalletId, receipt.RecipientWalletId, receipt.Amount.MinorUnits,
            receipt.Amount.Currency, credited ? nameof(TransferStatus.Completed) : nameof(TransferStatus.Rejected),
            credited ? null : receipt.RefusalReason, receipt.DecidedOn, receipt.DecidedOn);
    }
}
