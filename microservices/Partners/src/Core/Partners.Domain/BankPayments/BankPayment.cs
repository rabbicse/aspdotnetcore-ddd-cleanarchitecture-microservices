using System.Globalization;
using Partners.Domain.SeedWork;

namespace Partners.Domain.BankPayments;

/// <summary>The fake bank's definitive answer for a key.</summary>
public enum BankPaymentOutcome
{
    /// <summary>Paid; <see cref="BankPayment.BankReference"/> identifies the transfer.</summary>
    Accepted,

    /// <summary>Refused for good (<see cref="BankPayment.Code"/>, for example <c>account-closed</c>).</summary>
    Declined,
}

/// <summary>What the fake bank does with one call it has no definitive answer for yet (<see cref="FakeBankRules"/>).</summary>
public enum BankBehaviour
{
    /// <summary>Pays and answers <c>accepted</c>.</summary>
    Accept,

    /// <summary>Refuses for good (<c>account-closed</c>).</summary>
    Decline,

    /// <summary>A 503: nothing paid, answers <c>unavailable</c>, nothing remembered.</summary>
    Unavailable,

    /// <summary>Pays and remembers it, but the answer is lost (nothing is sent): the caller's timeout case.</summary>
    LoseAnswer,
}

/// <summary>The bank's codes: the <c>code</c> of <c>partners.bank-payment-declined/unavailable.v1</c>.</summary>
public static class BankCodes
{
    /// <summary>A permanent decline: the destination account is closed.</summary>
    public const string AccountClosed = "account-closed";

    /// <summary>A known key sent again with another amount or currency (a real API's 422). Not stored.</summary>
    public const string IdempotencyKeyReused = "idempotency-key-reused";

    /// <summary>Not processed (a 503): nothing was paid, try later.</summary>
    public const string Unavailable = "unavailable";
}

/// <summary>
/// The fake bank's memory of one idempotency key (Payout's payout id; table <c>fake_bank.payments</c>): how often it
/// was called and the first definitive answer it gave. Once a key is paid or declined, every later call gets the same
/// answer again (re-sent under the same event id) and nothing is paid twice. A 503 is not remembered, the call count is
/// (so <c>FLAKY-</c> keeps counting across restarts). The beneficiary reference is never stored.
/// </summary>
public sealed class BankPayment : AggregateRoot<Guid>
{
    /// <summary>Longest stored code or reference.</summary>
    public const int MaxCodeLength = 64;

    /// <summary>Required by EF Core.</summary>
    private BankPayment()
    {
        Currency = string.Empty;
    }

    private BankPayment(Guid payoutId, long amount, string currency, DateTime now) : base(payoutId)
    {
        Amount = amount;
        Currency = currency;
        FirstCallAt = now;
    }

    /// <summary>The idempotency key (Payout's payout id).</summary>
    public Guid IdempotencyKey => Id;

    /// <summary>The amount of the first call; a later call with the same key and another amount is refused.</summary>
    public long Amount { get; private set; }

    public string Currency { get; private set; }

    /// <summary>Calls received with this key, the first included.</summary>
    public int Calls { get; private set; }

    /// <summary>The definitive answer, once given; <see langword="null"/> before (only 503s so far).</summary>
    public BankPaymentOutcome? Outcome { get; private set; }

    /// <summary>The transfer's reference, when accepted.</summary>
    public string? BankReference { get; private set; }

    /// <summary>The decline code, when declined.</summary>
    public string? Code { get; private set; }

    /// <summary>The attempt (Payout's attempt number) the definitive answer was decided for.</summary>
    public int? AnsweredAttempt { get; private set; }

    public DateTime FirstCallAt { get; private set; }

    /// <summary>When the definitive answer was decided; the <c>occurred-on</c> of the answer, also when re-sent.</summary>
    public DateTime? AnsweredAt { get; private set; }

    /// <summary>The bank's reference for a paid key: stable, so a repeated call returns the same one.</summary>
    public static string ReferenceFor(Guid idempotencyKey) =>
        "FB-" + idempotencyKey.ToString("N", CultureInfo.InvariantCulture)[..16].ToUpperInvariant();

    /// <summary>The first call with a key: a record with no calls yet (<see cref="Call"/> counts it).</summary>
    /// <exception cref="DomainException">An empty key, a non-positive amount or a bad currency.</exception>
    public static BankPayment Open(Guid payoutId, long amount, string currency, DateTime now)
    {
        if (payoutId == Guid.Empty)
        {
            throw new DomainException("A bank payment needs the payout id (its idempotency key).");
        }

        MoneyRules.Validate(amount, currency);
        return new BankPayment(payoutId, amount, currency, now);
    }

    /// <summary>
    /// One call with this key for attempt <paramref name="attempt"/>: counted, then answered. A known key with another
    /// amount or currency is declined (<see cref="BankCodes.IdempotencyKeyReused"/>, not stored). A key with a
    /// definitive answer gets it again. Otherwise <paramref name="decide"/> picks the behaviour from the call count:
    /// accept or decline (stored and raised), unavailable (raised, not stored), or lose the answer (accepted and stored,
    /// nothing raised).
    /// </summary>
    /// <param name="decide">The fake bank's choice for a call with this call count (<see cref="FakeBankRules.Decide"/>).</param>
    /// <exception cref="DomainException">The attempt is not positive.</exception>
    public BankBehaviour? Call(int attempt, long amount, string currency, Func<int, BankBehaviour> decide, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(decide);
        if (attempt < 1)
        {
            throw new DomainException("An attempt is numbered from 1.");
        }

        Calls++;

        if (amount != Amount || !string.Equals(currency, Currency, StringComparison.Ordinal))
        {
            AddDomainEvent(new BankPaymentDeclinedDomainEvent(Id, attempt, BankCodes.IdempotencyKeyReused, stored: false, now));
            return null;
        }

        if (Outcome is not null)
        {
            RaiseAnswer();
            return null;
        }

        var behaviour = decide(Calls);
        switch (behaviour)
        {
            case BankBehaviour.Accept:
                Settle(BankPaymentOutcome.Accepted, attempt, now);
                RaiseAnswer();
                break;
            case BankBehaviour.Decline:
                Settle(BankPaymentOutcome.Declined, attempt, now);
                RaiseAnswer();
                break;
            case BankBehaviour.LoseAnswer:
                // Paid, but the answer never leaves: only the caller's next attempt with the same key learns of it.
                Settle(BankPaymentOutcome.Accepted, attempt, now);
                break;
            default:
                AddDomainEvent(new BankPaymentUnavailableDomainEvent(Id, attempt, BankCodes.Unavailable, now));
                break;
        }

        return behaviour;
    }

    protected override Guid GenerateNewId() => Guid.CreateVersion7();

    private void Settle(BankPaymentOutcome outcome, int attempt, DateTime now)
    {
        Outcome = outcome;
        AnsweredAttempt = attempt;
        AnsweredAt = now;
        if (outcome == BankPaymentOutcome.Accepted)
        {
            BankReference = ReferenceFor(Id);
        }
        else
        {
            Code = BankCodes.AccountClosed;
        }
    }

    private void RaiseAnswer()
    {
        if (Outcome == BankPaymentOutcome.Accepted)
        {
            AddDomainEvent(new BankPaymentAcceptedDomainEvent(Id, AnsweredAttempt!.Value, BankReference!, AnsweredAt!.Value));
        }
        else
        {
            AddDomainEvent(new BankPaymentDeclinedDomainEvent(Id, AnsweredAttempt!.Value, Code!, stored: true, AnsweredAt!.Value));
        }
    }
}

/// <summary>Port for <see cref="BankPayment"/>.</summary>
public interface IBankPaymentRepository
{
    Task<BankPayment?> GetAsync(Guid payoutId, CancellationToken cancellationToken);

    void Add(BankPayment payment);
}
