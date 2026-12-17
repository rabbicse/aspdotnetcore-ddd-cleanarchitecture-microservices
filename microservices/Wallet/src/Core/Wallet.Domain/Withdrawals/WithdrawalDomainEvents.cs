using Mehedi.Core.SharedKernel;

namespace Wallet.Domain.Withdrawals;

// Domain events of the Withdrawal saga. The mapper sends the request to payout.requests (key withdrawalId) and the
// outcomes to wallet.events (key walletId).

/// <summary>A withdrawal was accepted and its money is on hold; Payout must pay it out.</summary>
public sealed record WithdrawalRequestedDomainEvent : BaseDomainEvent
{
    public WithdrawalRequestedDomainEvent(
        Guid withdrawalId, Guid walletId, Guid customerId, long amount, string currency, string bankAccountRef,
        DateTime occurredOn)
        : base(nameof(WithdrawalRequestedDomainEvent), withdrawalId.ToString())
    {
        WithdrawalId = withdrawalId;
        WalletId = walletId;
        CustomerId = customerId;
        Amount = amount;
        Currency = currency;
        BankAccountRef = bankAccountRef;
        OccurredOn = occurredOn;
    }

    public Guid WithdrawalId { get; }

    public Guid WalletId { get; }

    public Guid CustomerId { get; }

    public long Amount { get; }

    public string Currency { get; }

    public string BankAccountRef { get; }
}

/// <summary>The bank paid out; the hold was captured.</summary>
public sealed record WithdrawalCompletedDomainEvent : BaseDomainEvent
{
    public WithdrawalCompletedDomainEvent(
        Guid withdrawalId, Guid walletId, Guid customerId, long amount, string currency, DateTime occurredOn)
        : base(nameof(WithdrawalCompletedDomainEvent), withdrawalId.ToString())
    {
        WithdrawalId = withdrawalId;
        WalletId = walletId;
        CustomerId = customerId;
        Amount = amount;
        Currency = currency;
        OccurredOn = occurredOn;
    }

    public Guid WithdrawalId { get; }

    public Guid WalletId { get; }

    public Guid CustomerId { get; }

    public long Amount { get; }

    public string Currency { get; }
}

/// <summary>The payout failed; the hold was released.</summary>
public sealed record WithdrawalFailedDomainEvent : BaseDomainEvent
{
    public WithdrawalFailedDomainEvent(
        Guid withdrawalId, Guid walletId, Guid customerId, long amount, string currency, string reasonCode,
        DateTime occurredOn)
        : base(nameof(WithdrawalFailedDomainEvent), withdrawalId.ToString())
    {
        WithdrawalId = withdrawalId;
        WalletId = walletId;
        CustomerId = customerId;
        Amount = amount;
        Currency = currency;
        ReasonCode = reasonCode;
        OccurredOn = occurredOn;
    }

    public Guid WithdrawalId { get; }

    public Guid WalletId { get; }

    public Guid CustomerId { get; }

    public long Amount { get; }

    public string Currency { get; }

    public string ReasonCode { get; }
}
