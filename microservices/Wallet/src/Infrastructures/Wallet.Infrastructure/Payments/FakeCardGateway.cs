using Wallet.Application.Abstractions;

namespace Wallet.Infrastructure.Payments;

/// <summary>
/// The showcase's card gateway (docs/wallet/README.md, case 3): it always approves. Idempotent by top-up id, like a real
/// gateway: the charge's reference is derived from the top-up id, so charging the same top-up again gives the same
/// answer. A real gateway would be an HTTP client with a timeout, retries and the top-up id as its idempotency key.
/// </summary>
internal sealed class FakeCardGateway : ICardGateway
{
    public Task<CardCharge> ChargeAsync(Guid topUpId, long amountMinor, string currency, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amountMinor);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new CardCharge(Approved: true, Reference: $"fake-card-{topUpId:N}"));
    }
}
