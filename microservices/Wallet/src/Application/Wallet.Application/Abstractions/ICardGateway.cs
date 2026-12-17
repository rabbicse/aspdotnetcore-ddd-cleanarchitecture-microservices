namespace Wallet.Application.Abstractions;

/// <summary>The card network's answer to a charge.</summary>
/// <param name="Approved">Whether the money was taken.</param>
/// <param name="Reference">The gateway's reference for the charge.</param>
/// <param name="DeclineReason">A reason code when not approved.</param>
public sealed record CardCharge(bool Approved, string Reference, string? DeclineReason = null);

/// <summary>
/// Charges a card for a top-up (port). The showcase uses a fake that always approves (docs/wallet/README.md, case 3).
/// Implementations must be idempotent by <paramref name="topUpId"/>: charging the same top-up twice takes the money once.
/// </summary>
public interface ICardGateway
{
    Task<CardCharge> ChargeAsync(Guid topUpId, long amountMinor, string currency, CancellationToken cancellationToken);
}
