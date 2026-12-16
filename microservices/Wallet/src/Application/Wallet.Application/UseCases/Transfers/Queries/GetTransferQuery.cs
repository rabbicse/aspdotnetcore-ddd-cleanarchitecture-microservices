using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Mediator;
using Wallet.Application.UseCases.Transfers.DTOs;
using Wallet.Domain.Transfers;

namespace Wallet.Application.UseCases.Transfers.Queries;

/// <summary>Where a transfer stands.</summary>
public sealed record GetTransferQuery(Guid TransferId) : IRequest<Result<TransferResponse>>;

public sealed class GetTransferQueryHandler(ITransferRepository transfers)
    : IRequestHandler<GetTransferQuery, Result<TransferResponse>>
{
    public async Task<Result<TransferResponse>> Handle(GetTransferQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var transfer = await transfers.GetAsync(request.TransferId, cancellationToken).ConfigureAwait(false);
        return transfer is null
            ? Result<TransferResponse>.NotFound($"No transfer found by Id: {request.TransferId}")
            : Result<TransferResponse>.Success(TransferResponse.From(transfer));
    }
}
