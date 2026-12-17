using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Mediator;
using Wallet.Application.Abstractions.Identity;
using Wallet.Application.UseCases.Transfers.DTOs;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UseCases.Transfers.Queries;

/// <summary>
/// Where a transfer stands. The owners of both wallets (sender and recipient) and operators may read it; anyone else
/// gets 403.
/// </summary>
public sealed record GetTransferQuery(Guid TransferId) : IRequest<Result<TransferResponse>>;

public sealed class GetTransferQueryHandler(
    ITransferRepository transfers, IWalletRepository wallets, ICurrentCaller caller)
    : IRequestHandler<GetTransferQuery, Result<TransferResponse>>
{
    public async Task<Result<TransferResponse>> Handle(GetTransferQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var transfer = await transfers.GetAsync(request.TransferId, cancellationToken).ConfigureAwait(false);
        if (transfer is null)
        {
            return Result<TransferResponse>.NotFound($"No transfer found by Id: {request.TransferId}");
        }

        if (!caller.IsOperator && !await IsPartyAsync(transfer, cancellationToken).ConfigureAwait(false))
        {
            return Result<TransferResponse>.Forbidden();
        }

        return Result<TransferResponse>.Success(TransferResponse.From(transfer));
    }

    private async Task<bool> IsPartyAsync(Transfer transfer, CancellationToken cancellationToken)
    {
        var sender = await wallets.GetAsync(transfer.FromWalletId, cancellationToken).ConfigureAwait(false);
        if (caller.Owns(sender?.OwnerId))
        {
            return true;
        }

        var recipient = await wallets.GetAsync(transfer.ToWalletId, cancellationToken).ConfigureAwait(false);
        return caller.Owns(recipient?.OwnerId);
    }
}
