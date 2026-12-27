using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Mediator;
using Wallet.Application.Abstractions;
using Wallet.Application.Abstractions.Identity;
using Wallet.Application.Sharding;
using Wallet.Application.UseCases.Transfers.DTOs;
using Wallet.Application.UseCases.Wallets.Queries;
using Wallet.Domain.Transfers;

namespace Wallet.Application.UseCases.Transfers.Queries;

/// <summary>
/// A wallet's transfer history (<c>GET /api/wallets/{walletId}/transfers</c>): the transfers it sent (any status) and
/// the ones that reached it (credited, or refused because it could not receive them), newest first, <see cref="Limit"/> at a time from <see cref="Offset"/>. Like the ledger: the wallet's owner and
/// operators (<c>wallet:read</c>) only, 403 otherwise. The other party's transfers to anyone else stay hidden.
/// </summary>
public sealed record GetWalletTransfersQuery(Guid WalletId, int Limit = GetLedgerQuery.DefaultLimit, int Offset = 0)
    : IRequest<Result<IReadOnlyList<TransferResponse>>>, IShardRouted
{
    /// <summary>Routes the request to its shard (<see cref="ShardRoutingBehavior{TRequest,TResponse}"/>).</summary>
    public ShardKey ShardKey => ShardKey.ForId(WalletId);
}

public sealed class GetWalletTransfersQueryValidator : AbstractValidator<GetWalletTransfersQuery>
{
    public GetWalletTransfersQueryValidator()
    {
        RuleFor(query => query.Limit).InclusiveBetween(1, GetLedgerQuery.MaxLimit);
        RuleFor(query => query.Offset).GreaterThanOrEqualTo(0);
    }
}

public sealed class GetWalletTransfersQueryHandler(IWalletReadStore reads, ICurrentCaller caller)
    : IRequestHandler<GetWalletTransfersQuery, Result<IReadOnlyList<TransferResponse>>>
{
    public async Task<Result<IReadOnlyList<TransferResponse>>> Handle(
        GetWalletTransfersQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var wallet = await reads.GetWalletAsync(request.WalletId, cancellationToken).ConfigureAwait(false);
        if (wallet is null)
        {
            return Result<IReadOnlyList<TransferResponse>>.NotFound($"No wallet found by Id: {request.WalletId}");
        }

        if (!caller.CanRead(wallet.OwnerId))
        {
            return Result<IReadOnlyList<TransferResponse>>.Forbidden();
        }

        // Sent transfers are on this shard; received ones are read from their receipts, which the credit writes here
        // whatever shard the sender is on. The newest offset + limit of each, merged by time, hold the page.
        var count = request.Offset + request.Limit;
        var sent = await reads.GetSentTransfersAsync(request.WalletId, count, cancellationToken).ConfigureAwait(false);
        var received = await reads.GetReceivedTransfersAsync(request.WalletId, count, cancellationToken).ConfigureAwait(false);
        return Result<IReadOnlyList<TransferResponse>>.Success(Merge(sent, received, request.Offset, request.Limit));
    }

    /// <summary>
    /// One page of a wallet's history, newest first (then by id, as the store orders each list): sent transfers by
    /// when they were requested, received ones by when they reached the wallet.
    /// </summary>
    public static IReadOnlyList<TransferResponse> Merge(
        IEnumerable<Transfer> sent, IEnumerable<TransferReceipt> received, int offset, int limit) =>
        [.. sent.Select(TransferResponse.From)
            .Concat(received.Select(TransferResponse.FromReceipt))
            .OrderByDescending(line => line.CreatedOn)
            .ThenByDescending(line => line.TransferId)
            .Skip(offset)
            .Take(limit)];
}
