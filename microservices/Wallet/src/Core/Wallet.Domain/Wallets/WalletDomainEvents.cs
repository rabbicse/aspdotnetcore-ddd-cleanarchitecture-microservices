using Mehedi.Core.SharedKernel;

namespace Wallet.Domain.Wallets;

// Domain events of the WalletAccount aggregate. OccurredOn comes from the aggregate's clock. Amounts and balances are
// minor units. WalletIntegrationEventMapper decides which of them leave the service (opened, topped up); the hold,
// transfer-received and lifecycle (suspended, reactivated, closed) events stay internal.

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

/// <summary>A cleared transfer was credited to the recipient's wallet; <see cref="Balance"/> is the balance after it.</summary>
public sealed record TransferReceivedDomainEvent : BaseDomainEvent
{
    public TransferReceivedDomainEvent(
        Guid walletId, Guid customerId, Guid transferId, long amount, string currency, long balance, DateTime occurredOn)
        : base(nameof(TransferReceivedDomainEvent), walletId.ToString())
    {
        WalletId = walletId;
        CustomerId = customerId;
        TransferId = transferId;
        Amount = amount;
        Currency = currency;
        Balance = balance;
        OccurredOn = occurredOn;
    }

    public Guid WalletId { get; }

    public Guid CustomerId { get; }

    public Guid TransferId { get; }

    public long Amount { get; }

    public string Currency { get; }

    public long Balance { get; }
}

/// <summary>KYC no longer vouches for the customer: the wallet takes no new money movement.</summary>
public sealed record WalletSuspendedDomainEvent : BaseDomainEvent
{
    public WalletSuspendedDomainEvent(Guid walletId, Guid customerId, string reasonCode, DateTime occurredOn)
        : base(nameof(WalletSuspendedDomainEvent), walletId.ToString())
    {
        WalletId = walletId;
        CustomerId = customerId;
        ReasonCode = reasonCode;
        OccurredOn = occurredOn;
    }

    public Guid WalletId { get; }

    public Guid CustomerId { get; }

    /// <summary><c>kyc-pending</c> or <c>kyc-rejected</c>.</summary>
    public string ReasonCode { get; }
}

/// <summary>KYC verified the customer again: the suspended wallet is active again.</summary>
public sealed record WalletReactivatedDomainEvent : BaseDomainEvent
{
    public WalletReactivatedDomainEvent(Guid walletId, Guid customerId, DateTime occurredOn)
        : base(nameof(WalletReactivatedDomainEvent), walletId.ToString())
    {
        WalletId = walletId;
        CustomerId = customerId;
        OccurredOn = occurredOn;
    }

    public Guid WalletId { get; }

    public Guid CustomerId { get; }
}

/// <summary>KYC deleted the customer: the wallet is closed for good; <see cref="Balance"/> is what it still holds.</summary>
public sealed record WalletClosedDomainEvent : BaseDomainEvent
{
    public WalletClosedDomainEvent(Guid walletId, Guid customerId, long balance, DateTime occurredOn)
        : base(nameof(WalletClosedDomainEvent), walletId.ToString())
    {
        WalletId = walletId;
        CustomerId = customerId;
        Balance = balance;
        OccurredOn = occurredOn;
    }

    public Guid WalletId { get; }

    public Guid CustomerId { get; }

    public long Balance { get; }
}

/// <summary>
/// The money of a transfer whose credit was refused (the recipient's wallet could not receive it) came back to the
/// sender's wallet. Internal: the transfer's <c>wallet.transfer-rejected.v1</c> is the public fact.
/// </summary>
public sealed record TransferRefundedDomainEvent : BaseDomainEvent
{
    public TransferRefundedDomainEvent(
        Guid walletId, Guid customerId, Guid transferId, long amount, string currency, long balance, DateTime occurredOn)
        : base(nameof(TransferRefundedDomainEvent), walletId.ToString())
    {
        WalletId = walletId;
        CustomerId = customerId;
        TransferId = transferId;
        Amount = amount;
        Currency = currency;
        Balance = balance;
        OccurredOn = occurredOn;
    }

    public Guid WalletId { get; }

    public Guid CustomerId { get; }

    public Guid TransferId { get; }

    public long Amount { get; }

    public string Currency { get; }

    public long Balance { get; }
}
