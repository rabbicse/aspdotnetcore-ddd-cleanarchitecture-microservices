using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Mediator;
using Wallet.Application.Abstractions.Identity;
using Wallet.Application.UseCases.Transfers.DTOs;
using Wallet.Application.UseCases.Wallets.Queries;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UseCases.Transfers.Queries;

/// <summary>
/// A wallet's transfer history (<c>GET /api/wallets/{walletId}/transfers</c>): the transfers it sent or received,
/// newest first, <see cref="Limit"/> at a time from <see cref="Offset"/>. Like the ledger: the wallet's owner and
/// operators (<c>wallet:read</c>) only, 403 otherwise. The other party's transfers to anyone else stay hidden.
/// </summary>
public sealed record GetWalletTransfersQuery(Guid WalletId, int Limit = GetLedgerQuery.DefaultLimit, int Offset = 0)
    : IRequest<Result<IReadOnlyList<TransferResponse>>>;

public sealed class GetWalletTransfersQueryValidator : AbstractValidator<GetWalletTransfersQuery>
{
    public GetWalletTransfersQueryValidator()
    {
        RuleFor(query => query.Limit).InclusiveBetween(1, GetLedgerQuery.MaxLimit);
        RuleFor(query => query.Offset).GreaterThanOrEqualTo(0);
    }
}

public sealed class GetWalletTransfersQueryHandler(
    IWalletRepository wallets, ITransferRepository transfers, ICurrentCaller caller)
    : IRequestHandler<GetWalletTransfersQuery, Result<IReadOnlyList<TransferResponse>>>
{
    public async Task<Result<IReadOnlyList<TransferResponse>>> Handle(
        GetWalletTransfersQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var wallet = await wallets.GetAsync(request.WalletId, cancellationToken).ConfigureAwait(false);
        if (wallet is null)
        {
            return Result<IReadOnlyList<TransferResponse>>.NotFound($"No wallet found by Id: {request.WalletId}");
        }

        if (!caller.CanRead(wallet.OwnerId))
        {
            return Result<IReadOnlyList<TransferResponse>>.Forbidden();
        }

        var page = await transfers.ListByWalletAsync(request.WalletId, request.Offset, request.Limit, cancellationToken)
            .ConfigureAwait(false);
        return Result<IReadOnlyList<TransferResponse>>.Success([.. page.Select(TransferResponse.From)]);
    }
}
