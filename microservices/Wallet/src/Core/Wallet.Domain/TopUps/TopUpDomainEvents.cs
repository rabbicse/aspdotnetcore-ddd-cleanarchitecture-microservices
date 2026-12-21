using Mehedi.Core.SharedKernel;

namespace Wallet.Domain.TopUps;

// Domain events of the TopUp aggregate. Ids, amounts (minor units), currencies and reason codes only. The mapper sends
// the charge request, and every repeat of it, to partners.card-charge-requests (key topUpId) and the decline to
// wallet.events (key walletId); the credit itself is the wallet's WalletToppedUpDomainEvent.

/// <summary>A top-up was accepted; the card gateway must charge <see cref="Amount"/>.</summary>
public sealed record TopUpRequestedDomainEvent : BaseDomainEvent
{
    public TopUpRequestedDomainEvent(Guid topUpId, Guid walletId, Guid customerId, long amount, string currency, DateTime occurredOn)
        : base(nameof(TopUpRequestedDomainEvent), topUpId.ToString())
    {
        TopUpId = topUpId;
        WalletId = walletId;
        CustomerId = customerId;
        Amount = amount;
        Currency = currency;
        OccurredOn = occurredOn;
    }

    public Guid TopUpId { get; }

    public Guid WalletId { get; }

    public Guid CustomerId { get; }

    public long Amount { get; }

    public string Currency { get; }
}

/// <summary>The card gateway declined a top-up; nothing was credited.</summary>
public sealed record TopUpDeclinedDomainEvent : BaseDomainEvent
{
    public TopUpDeclinedDomainEvent(
        Guid topUpId, Guid walletId, Guid customerId, long amount, string currency, string reasonCode, DateTime occurredOn)
        : base(nameof(TopUpDeclinedDomainEvent), topUpId.ToString())
    {
        TopUpId = topUpId;
        WalletId = walletId;
        CustomerId = customerId;
        Amount = amount;
        Currency = currency;
        ReasonCode = reasonCode;
        OccurredOn = occurredOn;
    }

    public Guid TopUpId { get; }

    public Guid WalletId { get; }

    public Guid CustomerId { get; }

    public long Amount { get; }

    public string Currency { get; }

    public string ReasonCode { get; }
}

/// <summary>
/// A pending top-up's charge was asked for again (its request or the answer may have been lost); the card gateway is
/// idempotent on <see cref="TopUpId"/>, so it re-sends the answer it kept or charges once. <see cref="Resends"/> counts
/// the repeats, this one included.
/// </summary>
public sealed record TopUpChargeRequestedAgainDomainEvent : BaseDomainEvent
{
    public TopUpChargeRequestedAgainDomainEvent(
        Guid topUpId, Guid walletId, Guid customerId, long amount, string currency, int resends, DateTime occurredOn)
        : base(nameof(TopUpChargeRequestedAgainDomainEvent), topUpId.ToString())
    {
        TopUpId = topUpId;
        WalletId = walletId;
        CustomerId = customerId;
        Amount = amount;
        Currency = currency;
        Resends = resends;
        OccurredOn = occurredOn;
    }

    public Guid TopUpId { get; }

    public Guid WalletId { get; }

    public Guid CustomerId { get; }

    public long Amount { get; }

    public string Currency { get; }

    public int Resends { get; }
}
