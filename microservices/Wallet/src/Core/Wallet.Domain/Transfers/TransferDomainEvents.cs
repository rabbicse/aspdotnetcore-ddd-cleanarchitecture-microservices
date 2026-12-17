using Mehedi.Core.SharedKernel;

namespace Wallet.Domain.Transfers;

// Domain events of the Transfer saga. Ids, amounts (minor units), currencies and reason codes only. The mapper sends
// the request to screening.requests (key transferId) and the outcomes to wallet.events (key: the sender's wallet).

/// <summary>A transfer was accepted and the sender's money is on hold; Screening must decide.</summary>
public sealed record TransferRequestedDomainEvent : BaseDomainEvent
{
    public TransferRequestedDomainEvent(
        Guid transferId, Guid senderWalletId, Guid senderCustomerId, Guid recipientWalletId, Guid recipientCustomerId,
        long amount, string currency, DateTime occurredOn)
        : base(nameof(TransferRequestedDomainEvent), transferId.ToString())
    {
        TransferId = transferId;
        SenderWalletId = senderWalletId;
        SenderCustomerId = senderCustomerId;
        RecipientWalletId = recipientWalletId;
        RecipientCustomerId = recipientCustomerId;
        Amount = amount;
        Currency = currency;
        OccurredOn = occurredOn;
    }

    public Guid TransferId { get; }

    public Guid SenderWalletId { get; }

    public Guid SenderCustomerId { get; }

    public Guid RecipientWalletId { get; }

    public Guid RecipientCustomerId { get; }

    public long Amount { get; }

    public string Currency { get; }
}

/// <summary>Screening cleared the transfer; both wallets were posted.</summary>
public sealed record TransferCompletedDomainEvent : BaseDomainEvent
{
    public TransferCompletedDomainEvent(
        Guid transferId, Guid senderWalletId, Guid senderCustomerId, Guid recipientWalletId, Guid recipientCustomerId,
        long amount, string currency, DateTime occurredOn)
        : base(nameof(TransferCompletedDomainEvent), transferId.ToString())
    {
        TransferId = transferId;
        SenderWalletId = senderWalletId;
        SenderCustomerId = senderCustomerId;
        RecipientWalletId = recipientWalletId;
        RecipientCustomerId = recipientCustomerId;
        Amount = amount;
        Currency = currency;
        OccurredOn = occurredOn;
    }

    public Guid TransferId { get; }

    public Guid SenderWalletId { get; }

    public Guid SenderCustomerId { get; }

    public Guid RecipientWalletId { get; }

    public Guid RecipientCustomerId { get; }

    public long Amount { get; }

    public string Currency { get; }
}

/// <summary>Screening flagged the transfer; the hold was released.</summary>
public sealed record TransferRejectedDomainEvent : BaseDomainEvent
{
    public TransferRejectedDomainEvent(
        Guid transferId, Guid senderWalletId, Guid senderCustomerId, long amount, string currency, string reasonCode,
        DateTime occurredOn)
        : base(nameof(TransferRejectedDomainEvent), transferId.ToString())
    {
        TransferId = transferId;
        SenderWalletId = senderWalletId;
        SenderCustomerId = senderCustomerId;
        Amount = amount;
        Currency = currency;
        ReasonCode = reasonCode;
        OccurredOn = occurredOn;
    }

    public Guid TransferId { get; }

    public Guid SenderWalletId { get; }

    public Guid SenderCustomerId { get; }

    public long Amount { get; }

    public string Currency { get; }

    public string ReasonCode { get; }
}
