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
}
