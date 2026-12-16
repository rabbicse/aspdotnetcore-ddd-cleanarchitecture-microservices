using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Mediator;
using Wallet.Application.UseCases.Wallets.DTOs;
using Wallet.Domain.Ledger;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UseCases.Wallets.Queries;

// Wallet has no separate read model: its queries read the write database (one row and its open holds), which is
// strongly consistent, unlike KYC's projections.

/// <summary>A wallet by its id.</summary>
public sealed record GetWalletQuery(Guid WalletId) : IRequest<Result<WalletResponse>>;

/// <summary>A customer's wallet (one per verified customer).</summary>
public sealed record GetWalletByCustomerQuery(Guid CustomerId) : IRequest<Result<WalletResponse>>;

/// <summary>A wallet's ledger lines, newest first.</summary>
public sealed record GetLedgerQuery(Guid WalletId, int Limit = GetLedgerQuery.DefaultLimit)
    : IRequest<Result<IReadOnlyList<LedgerEntryResponse>>>
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 500;
}

public sealed class GetWalletByCustomerQueryValidator : AbstractValidator<GetWalletByCustomerQuery>
{
    public GetWalletByCustomerQueryValidator() => RuleFor(query => query.CustomerId).NotEmpty();
}

public sealed class GetLedgerQueryValidator : AbstractValidator<GetLedgerQuery>
{
    public GetLedgerQueryValidator() =>
        RuleFor(query => query.Limit).InclusiveBetween(1, GetLedgerQuery.MaxLimit);
}

public sealed class WalletQueryHandlers(IWalletRepository wallets, ILedger ledger) :
    IRequestHandler<GetWalletQuery, Result<WalletResponse>>,
    IRequestHandler<GetWalletByCustomerQuery, Result<WalletResponse>>,
    IRequestHandler<GetLedgerQuery, Result<IReadOnlyList<LedgerEntryResponse>>>
{
    public async Task<Result<WalletResponse>> Handle(GetWalletQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var wallet = await wallets.GetAsync(request.WalletId, cancellationToken).ConfigureAwait(false);
        return wallet is null
            ? Result<WalletResponse>.NotFound($"No wallet found by Id: {request.WalletId}")
            : Result<WalletResponse>.Success(WalletResponse.From(wallet));
    }

    public async Task<Result<WalletResponse>> Handle(GetWalletByCustomerQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var wallet = await wallets.GetByCustomerIdAsync(request.CustomerId, cancellationToken).ConfigureAwait(false);
        return wallet is null
            ? Result<WalletResponse>.NotFound($"No wallet found for customer: {request.CustomerId}")
            : Result<WalletResponse>.Success(WalletResponse.From(wallet));
    }

    public async Task<Result<IReadOnlyList<LedgerEntryResponse>>> Handle(GetLedgerQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await wallets.GetAsync(request.WalletId, cancellationToken).ConfigureAwait(false) is null)
        {
            return Result<IReadOnlyList<LedgerEntryResponse>>.NotFound($"No wallet found by Id: {request.WalletId}");
        }

        var entries = await ledger.GetEntriesAsync(request.WalletId, request.Limit, cancellationToken).ConfigureAwait(false);
        return Result<IReadOnlyList<LedgerEntryResponse>>.Success([.. entries.Select(LedgerEntryResponse.From)]);
    }
}
