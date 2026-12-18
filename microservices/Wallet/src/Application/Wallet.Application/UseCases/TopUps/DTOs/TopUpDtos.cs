using Wallet.Domain.TopUps;

namespace Wallet.Application.UseCases.TopUps.DTOs;

/// <summary>
/// A top-up was accepted (202): the card gateway is asked to charge it. <c>GET /api/top-ups/{topUpId}</c> shows where it
/// stands. Status is always <c>Pending</c> here.
/// </summary>
public sealed record TopUpAcceptedResponse(Guid TopUpId, string Status);

/// <summary>A top-up: <c>GET /api/top-ups/{topUpId}</c>. Status is <c>Pending</c>, <c>Completed</c> or <c>Declined</c>.</summary>
public sealed record TopUpResponse(
    Guid TopUpId,
    Guid WalletId,
    long Amount,
    string Currency,
    string Status,
    string? DeclineReason,
    DateTime CreatedOn,
    DateTime UpdatedOn)
{
    public static TopUpResponse From(TopUp topUp)
    {
        ArgumentNullException.ThrowIfNull(topUp);
        return new TopUpResponse(
            topUp.Id, topUp.WalletId, topUp.Amount.MinorUnits, topUp.Amount.Currency, topUp.Status.ToString(),
            topUp.DeclineReason, topUp.CreatedOn, topUp.UpdatedOn);
    }
}
