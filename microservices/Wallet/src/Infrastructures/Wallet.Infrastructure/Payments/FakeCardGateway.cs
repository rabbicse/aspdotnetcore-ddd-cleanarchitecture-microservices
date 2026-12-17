using System.Collections.Concurrent;
using Wallet.Application.Abstractions;

namespace Wallet.Infrastructure.Payments;

/// <summary>
/// The showcase's card gateway (docs/wallet/README.md, case 3): it approves every charge, and it is idempotent by
/// top-up id the way a real gateway is by its idempotency key. It remembers each charge (in memory, per process): the
/// same top-up id again returns the first answer and takes no money; the same top-up id with another amount or currency
/// is declined (<c>idempotency-key-mismatch</c>), as a real gateway refuses a reused key with a different request.
/// </summary>
/// <remarks>
/// A real gateway would be an <see cref="HttpClient"/> (typed client, timeout shorter than
/// <c>Idempotency:InFlightLease</c>) sending <c>POST /charges</c> with the header
/// <c>Idempotency-Key: wallet-top-up-{topUpId}</c> and the amount in minor units. It retries timeouts, connection errors
/// and 5xx with the same key (the gateway replays its stored answer, so the card is charged once), treats the gateway's
/// "request in progress" (409) as a retry, and never retries a 4xx decline. If every retry fails, the top-up stays in
/// flight; the client's retry after the lease resumes it with the same top-up id. A top-up left in flight longer than
/// the gateway keeps its keys needs reconciliation against the gateway's report (not built: the gateway is fake).
/// </remarks>
public sealed class FakeCardGateway : ICardGateway
{
    /// <summary>The decline reason for a top-up id charged before with another amount or currency.</summary>
    public const string IdempotencyMismatch = "idempotency-key-mismatch";

    private readonly ConcurrentDictionary<Guid, (long Amount, string Currency, CardCharge Charge)> _charges = new();

    /// <summary>How many distinct charges took money (for tests).</summary>
    public int ChargeCount => _charges.Count;

    public Task<CardCharge> ChargeAsync(Guid topUpId, long amountMinor, string currency, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amountMinor);
        ArgumentException.ThrowIfNullOrWhiteSpace(currency);
        cancellationToken.ThrowIfCancellationRequested();

        var first = _charges.GetOrAdd(
            topUpId,
            id => (amountMinor, currency, new CardCharge(Approved: true, Reference: $"fake-card-{id:N}")));

        return Task.FromResult(first.Amount == amountMinor && first.Currency == currency
            ? first.Charge
            : new CardCharge(Approved: false, Reference: first.Charge.Reference, DeclineReason: IdempotencyMismatch));
    }
}
