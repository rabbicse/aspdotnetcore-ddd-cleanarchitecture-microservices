using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Payout.Application.Abstractions.Bank;
using Payout.Infrastructure.Persistence;

namespace Payout.Infrastructure.Bank;

/// <summary>What the fake bank knows about a key when a call arrives.</summary>
/// <param name="Calls">Calls with this key so far, this one included.</param>
/// <param name="Amount">The amount of the first call.</param>
/// <param name="Currency">The currency of the first call.</param>
/// <param name="Answer">The definitive answer given before, if any.</param>
public sealed record FakeBankRecord(int Calls, long Amount, string Currency, BankPayoutResponse? Answer);

/// <summary>
/// The fake bank's durable memory (<see cref="FakeBankPayment"/>, table <c>fake_bank.payments</c>): every call is
/// counted, and the first definitive answer for a key is kept for good, so a repeated call, a second processor that
/// took over a lease, or a call after a restart (a new <see cref="FakeBank"/>) gets the same answer and pays nothing
/// twice.
/// </summary>
/// <remarks>
/// Each operation runs in a scope, and so a <see cref="PayoutDbContext"/>, of its own: the bank's writes commit on
/// their own, never with Payout's, as a real partner's would. Every write is one conditional statement (or an insert
/// that loses to a concurrent one on the primary key), so concurrent calls with one key agree: the first answer wins.
/// </remarks>
public sealed class FakeBankLedger(IServiceScopeFactory scopes)
{
    private const string Accepted = nameof(BankOutcome.Accepted);
    private const string Declined = nameof(BankOutcome.Declined);

    /// <summary>Counts a call with <paramref name="request"/>'s key and returns what the bank knows about the key.</summary>
    public async Task<FakeBankRecord> RecordCallAsync(BankPayoutRequest request, DateTime now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var scope = scopes.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<PayoutDbContext>();

        if (await CountCallAsync(dbContext, request.IdempotencyKey, cancellationToken).ConfigureAwait(false) == 0)
        {
            dbContext.Set<FakeBankPayment>().Add(new FakeBankPayment(request.IdempotencyKey, request.Amount, request.Currency, now));
            try
            {
                await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException)
            {
                // A concurrent first call with the same key inserted the row: count this call on it.
                dbContext.ChangeTracker.Clear();
                await CountCallAsync(dbContext, request.IdempotencyKey, cancellationToken).ConfigureAwait(false);
            }
        }

        var payment = await LoadAsync(dbContext, request.IdempotencyKey, cancellationToken).ConfigureAwait(false);
        return new FakeBankRecord(payment.Calls, payment.Amount, payment.Currency, AnswerOf(payment));
    }

    /// <summary>
    /// Records <paramref name="answer"/> (accepted or declined) as the key's definitive answer unless one was recorded
    /// already, and returns the one that stands.
    /// </summary>
    public async Task<BankPayoutResponse> SettleAsync(
        Guid idempotencyKey, BankPayoutResponse answer, DateTime now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(answer);
        if (answer.Outcome == BankOutcome.Unavailable)
        {
            throw new ArgumentException("Only a definitive answer (accepted or declined) is settled.", nameof(answer));
        }

        await using var scope = scopes.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<PayoutDbContext>();
        var outcome = answer.Outcome == BankOutcome.Accepted ? Accepted : Declined;

        // Only the first definitive answer is written; a concurrent call that settled first keeps its answer.
        await dbContext.Set<FakeBankPayment>()
            .Where(payment => payment.IdempotencyKey == idempotencyKey && payment.Outcome == null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(payment => payment.Outcome, outcome)
                    .SetProperty(payment => payment.BankReference, answer.BankReference)
                    .SetProperty(payment => payment.Code, answer.Code)
                    .SetProperty(payment => payment.AnsweredAt, now),
                cancellationToken).ConfigureAwait(false);

        var payment = await LoadAsync(dbContext, idempotencyKey, cancellationToken).ConfigureAwait(false);
        return AnswerOf(payment)
               ?? throw new InvalidOperationException($"The fake bank has no answer for key {idempotencyKey} after settling it.");
    }

    private static Task<int> CountCallAsync(PayoutDbContext dbContext, Guid idempotencyKey, CancellationToken cancellationToken) =>
        dbContext.Set<FakeBankPayment>()
            .Where(payment => payment.IdempotencyKey == idempotencyKey)
            .ExecuteUpdateAsync(setters => setters.SetProperty(payment => payment.Calls, payment => payment.Calls + 1), cancellationToken);

    private static Task<FakeBankPayment> LoadAsync(PayoutDbContext dbContext, Guid idempotencyKey, CancellationToken cancellationToken) =>
        dbContext.Set<FakeBankPayment>().AsNoTracking().SingleAsync(payment => payment.IdempotencyKey == idempotencyKey, cancellationToken);

    private static BankPayoutResponse? AnswerOf(FakeBankPayment payment) => payment.Outcome switch
    {
        Accepted => BankPayoutResponse.Accepted(payment.BankReference!),
        Declined => BankPayoutResponse.Declined(payment.Code!),
        _ => null,
    };
}
