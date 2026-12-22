using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Mediator;
using Wallet.Application.Abstractions;
using Wallet.Application.Abstractions.Activity;
using Wallet.Application.Abstractions.Identity;
using Wallet.Application.UseCases.Wallets.Queries;

namespace Wallet.Application.UseCases.Activity.Queries;

/// <summary>
/// A wallet's activity feed (<c>GET /api/wallets/{walletId}/activity</c>): what happened to it, newest first,
/// <see cref="Limit"/> at a time; <see cref="PageState"/> is the previous page's <c>nextPageState</c>. Like the ledger:
/// the wallet's owner and operators (<c>wallet:read</c>) only, 403 otherwise. The ownership check reads PostgreSQL
/// (the source of truth); the entries come from the feed's store, a projection that may lag the ledger by the time
/// Wallet.Worker takes to consume <c>wallet.events</c> (seconds).
/// </summary>
public sealed record GetWalletActivityQuery(Guid WalletId, int Limit = GetLedgerQuery.DefaultLimit, string? PageState = null)
    : IRequest<Result<WalletActivityPageResponse>>;

/// <summary>A page of the feed and the token of the next one (null: no more entries).</summary>
public sealed record WalletActivityPageResponse(IReadOnlyList<WalletActivityItemResponse> Items, string? NextPageState);

/// <summary>One entry of the feed (see <see cref="WalletActivityEntry"/>).</summary>
public sealed record WalletActivityItemResponse(
    Guid EventId,
    DateTime OccurredAt,
    string Kind,
    Guid ReferenceId,
    Guid? CounterpartyWalletId,
    long Amount,
    long BalanceChange,
    string Currency,
    long? BalanceAfter,
    string? ReasonCode)
{
    public static WalletActivityItemResponse From(WalletActivityEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new WalletActivityItemResponse(
            entry.EventId, entry.OccurredAt, entry.Kind.Name(), entry.ReferenceId, entry.CounterpartyWalletId,
            entry.Amount, entry.BalanceChange, entry.Currency, entry.BalanceAfter, entry.ReasonCode);
    }
}

public sealed class GetWalletActivityQueryValidator : AbstractValidator<GetWalletActivityQuery>
{
    public GetWalletActivityQueryValidator()
    {
        RuleFor(query => query.Limit).InclusiveBetween(1, GetLedgerQuery.MaxLimit);
        RuleFor(query => query.PageState)
            .Must(WalletActivityPageToken.IsWellFormed)
            .When(query => query.PageState is not null)
            .WithMessage("pageState is not a page token of this feed. Send back nextPageState unchanged.");
    }
}

public sealed class GetWalletActivityQueryHandler(IWalletReadStore reads, IWalletActivityStore activity, ICurrentCaller caller)
    : IRequestHandler<GetWalletActivityQuery, Result<WalletActivityPageResponse>>
{
    public async Task<Result<WalletActivityPageResponse>> Handle(
        GetWalletActivityQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!activity.IsEnabled)
        {
            return Result<WalletActivityPageResponse>.Unavailable(WalletActivityMessages.TurnedOff);
        }

        var wallet = await reads.GetWalletAsync(request.WalletId, cancellationToken).ConfigureAwait(false);
        if (wallet is null)
        {
            return Result<WalletActivityPageResponse>.NotFound($"No wallet found by Id: {request.WalletId}");
        }

        if (!caller.CanRead(wallet.OwnerId))
        {
            return Result<WalletActivityPageResponse>.Forbidden();
        }

        WalletActivityPosition? from = null;
        if (request.PageState is not null && !WalletActivityPageToken.TryDecode(request.PageState, wallet.Id, out from))
        {
            return Invalid("pageState was issued for another wallet.");
        }

        WalletActivityPage page;
        try
        {
            page = await activity.ReadAsync(wallet.Id, request.Limit, from, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidActivityCursorException)
        {
            return Invalid("pageState is not a page token of this feed. Send back nextPageState unchanged.");
        }
        catch (WalletActivityStoreUnavailableException)
        {
            return Result<WalletActivityPageResponse>.Unavailable(WalletActivityMessages.Unavailable);
        }

        var next = page.Next is null ? null : WalletActivityPageToken.Encode(wallet.Id, page.Next);
        return Result<WalletActivityPageResponse>.Success(
            new WalletActivityPageResponse([.. page.Entries.Select(WalletActivityItemResponse.From)], next));
    }

    private static Result<WalletActivityPageResponse> Invalid(string message) =>
        Result<WalletActivityPageResponse>.Invalid(
            new Mehedi.Application.SharedKernel.Exceptions.ValidationException(message) { Identifier = "pageState" });
}
