using Mehedi.Core.SharedKernel;

namespace Wallet.Domain.TopUps;

// Domain events of the TopUp aggregate. Ids, amounts (minor units), currencies and reason codes only. The mapper sends
// the charge request to partners.card-charge-requests (key topUpId) and the decline to wallet.events (key walletId);
// the credit itself is the wallet's WalletToppedUpDomainEvent.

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
