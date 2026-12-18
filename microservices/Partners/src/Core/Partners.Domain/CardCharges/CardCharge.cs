using System.Globalization;
using Partners.Domain.SeedWork;

namespace Partners.Domain.CardCharges;

/// <summary>The fake card gateway's answer to a charge.</summary>
public enum CardChargeOutcome
{
    /// <summary>The card was charged.</summary>
    Approved,

    /// <summary>The charge was refused; nothing was taken.</summary>
    Declined,
}

/// <summary>Why the fake card gateway refused a charge: the <c>reasonCode</c> of <c>partners.card-charge-declined.v1</c>.</summary>
public static class CardDeclineReasons
{
    /// <summary>The card was declined (the gateway's random declines, <c>Partners:CardGateway:DeclineRate</c>).</summary>
    public const string CardDeclined = "card-declined";

    /// <summary>A known top-up id was sent again with another amount or currency (a real gateway's 422). Not stored.</summary>
    public const string IdempotencyKeyMismatch = "idempotency-key-mismatch";
}

/// <summary>
/// One charge of the fake card gateway, keyed by Wallet's top-up id (the gateway's idempotency key). The answer is
/// decided once and kept for good: a repeated request with the same top-up id, amount and currency gets the same answer
/// again (re-sent under the same event id) and takes no money twice. Table <c>fake_card.charges</c>.
/// </summary>
public sealed class CardCharge : AggregateRoot<Guid>
{
    /// <summary>Longest stored reason code.</summary>
    public const int MaxCodeLength = 64;

    /// <summary>Required by EF Core.</summary>
    private CardCharge()
    {
        Currency = string.Empty;
    }

    private CardCharge(Guid topUpId, Guid walletId, long amount, string currency, DateTime now) : base(topUpId)
    {
        WalletId = walletId;
        Amount = amount;
        Currency = currency;
        Requests = 1;
        FirstRequestedAt = now;
        AnsweredAt = now;
    }

    /// <summary>The top-up id: the idempotency key.</summary>
    public Guid TopUpId => Id;

    /// <summary>The wallet the top-up is for (Wallet's id, for the record only).</summary>
    public Guid WalletId { get; private set; }

    /// <summary>The amount of the first request, in minor units.</summary>
    public long Amount { get; private set; }

    /// <summary>The currency of the first request.</summary>
    public string Currency { get; private set; }

    public CardChargeOutcome Outcome { get; private set; }

    /// <summary>The gateway's reference for an approved charge (<c>fake-card-{topUpId:N}</c>).</summary>
    public string? Reference { get; private set; }

    /// <summary>Why it was declined (<see cref="CardDeclineReasons"/>), when declined.</summary>
    public string? ReasonCode { get; private set; }

    /// <summary>Requests received for this top-up id, the first included.</summary>
    public int Requests { get; private set; }

    public DateTime FirstRequestedAt { get; private set; }

    /// <summary>When the answer was decided; the <c>occurred-on</c> of the answer, also when it is re-sent.</summary>
    public DateTime AnsweredAt { get; private set; }

    /// <summary>The gateway's reference for a charged top-up: stable, so a re-sent answer carries the same one.</summary>
    public static string ReferenceFor(Guid topUpId) => "fake-card-" + topUpId.ToString("N", CultureInfo.InvariantCulture);

    /// <summary>
    /// The first request for a top-up id: charges the card (or declines it when <paramref name="decline"/>), keeps the
    /// answer and raises it (<see cref="CardChargeApprovedDomainEvent"/> or <see cref="CardChargeDeclinedDomainEvent"/>).
    /// </summary>
    /// <exception cref="DomainException">An empty id, a non-positive amount or a bad currency.</exception>
    public static CardCharge Charge(Guid topUpId, Guid walletId, long amount, string currency, bool decline, DateTime now)
    {
        if (topUpId == Guid.Empty || walletId == Guid.Empty)
        {
            throw new DomainException("A card charge needs the top-up id and the wallet id.");
        }

        MoneyRules.Validate(amount, currency);

        var charge = new CardCharge(topUpId, walletId, amount, currency, now);
        if (decline)
        {
            charge.Outcome = CardChargeOutcome.Declined;
            charge.ReasonCode = CardDeclineReasons.CardDeclined;
        }
        else
        {
            charge.Outcome = CardChargeOutcome.Approved;
            charge.Reference = ReferenceFor(topUpId);
        }

        charge.RaiseAnswer();
        return charge;
    }

    /// <summary>
    /// A repeated request for this top-up id. The same amount and currency get the stored answer again (raised once
    /// more, with the original time, so it is re-sent under the same event id); another amount or currency is declined
    /// with <see cref="CardDeclineReasons.IdempotencyKeyMismatch"/>, which is not stored.
    /// </summary>
    /// <returns><see langword="true"/> if the stored answer was re-sent; <see langword="false"/> for a mismatch.</returns>
    public bool Repeat(long amount, string currency, DateTime now)
    {
        Requests++;
        if (amount != Amount || !string.Equals(currency, Currency, StringComparison.Ordinal))
        {
            AddDomainEvent(new CardChargeDeclinedDomainEvent(
                Id, amount, currency, CardDeclineReasons.IdempotencyKeyMismatch, stored: false, now));
            return false;
        }

        RaiseAnswer();
        return true;
    }

    protected override Guid GenerateNewId() => Guid.CreateVersion7();

    private void RaiseAnswer()
    {
        if (Outcome == CardChargeOutcome.Approved)
        {
            AddDomainEvent(new CardChargeApprovedDomainEvent(Id, Amount, Currency, Reference!, AnsweredAt));
        }
        else
        {
            AddDomainEvent(new CardChargeDeclinedDomainEvent(Id, Amount, Currency, ReasonCode!, stored: true, AnsweredAt));
        }
    }
}

/// <summary>Port for <see cref="CardCharge"/>.</summary>
public interface ICardChargeRepository
{
    Task<CardCharge?> GetAsync(Guid topUpId, CancellationToken cancellationToken);

    void Add(CardCharge charge);
}
