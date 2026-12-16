using Mehedi.Core.SharedKernel;

namespace Wallet.Domain.Wallets;

// Domain events of the WalletAccount aggregate. OccurredOn comes from the aggregate's clock. Amounts and balances are
// minor units. WalletIntegrationEventMapper decides which of them leave the service (opened, topped up); the hold
// events stay internal until the sagas use them.

/// <summary>A wallet was opened with a zero balance.</summary>
public sealed record WalletOpenedDomainEvent : BaseDomainEvent
{
    public WalletOpenedDomainEvent(Guid walletId, Guid customerId, string currency, DateTime occurredOn)
        : base(nameof(WalletOpenedDomainEvent), walletId.ToString())
    {
        WalletId = walletId;
        CustomerId = customerId;
        Currency = currency;
        OccurredOn = occurredOn;
    }

    public Guid WalletId { get; }

    public Guid CustomerId { get; }

    public string Currency { get; }
}

/// <summary>A top-up was credited; <see cref="Balance"/> is the balance after it.</summary>
public sealed record WalletToppedUpDomainEvent : BaseDomainEvent
{
    public WalletToppedUpDomainEvent(
        Guid walletId, Guid customerId, Guid topUpId, long amount, string currency, long balance, DateTime occurredOn)
        : base(nameof(WalletToppedUpDomainEvent), walletId.ToString())
    {
        WalletId = walletId;
        CustomerId = customerId;
        TopUpId = topUpId;
        Amount = amount;
        Currency = currency;
        Balance = balance;
        OccurredOn = occurredOn;
    }

    public Guid WalletId { get; }

    public Guid CustomerId { get; }

    public Guid TopUpId { get; }

    public long Amount { get; }

    public string Currency { get; }

    public long Balance { get; }
}

/// <summary>Money was reserved for a saga.</summary>
public sealed record HoldPlacedDomainEvent : BaseDomainEvent
{
    public HoldPlacedDomainEvent(Guid walletId, Guid holdId, long amount, HoldReason reason, Guid reasonId, DateTime occurredOn)
        : base(nameof(HoldPlacedDomainEvent), walletId.ToString())
    {
        WalletId = walletId;
        HoldId = holdId;
        Amount = amount;
        Reason = reason;
        ReasonId = reasonId;
        OccurredOn = occurredOn;
    }

    public Guid WalletId { get; }

    public Guid HoldId { get; }

    public long Amount { get; }

    public HoldReason Reason { get; }

    public Guid ReasonId { get; }
}

/// <summary>Held money left the wallet.</summary>
public sealed record HoldCapturedDomainEvent : BaseDomainEvent
{
    public HoldCapturedDomainEvent(Guid walletId, Guid holdId, long amount, DateTime occurredOn)
        : base(nameof(HoldCapturedDomainEvent), walletId.ToString())
    {
        WalletId = walletId;
        HoldId = holdId;
        Amount = amount;
        OccurredOn = occurredOn;
    }

    public Guid WalletId { get; }

    public Guid HoldId { get; }

    public long Amount { get; }
}

/// <summary>A hold was lifted (compensation).</summary>
public sealed record HoldReleasedDomainEvent : BaseDomainEvent
{
    public HoldReleasedDomainEvent(Guid walletId, Guid holdId, long amount, DateTime occurredOn)
        : base(nameof(HoldReleasedDomainEvent), walletId.ToString())
    {
        WalletId = walletId;
        HoldId = holdId;
        Amount = amount;
        OccurredOn = occurredOn;
    }

    public Guid WalletId { get; }

    public Guid HoldId { get; }

    public long Amount { get; }
}
