using Mehedi.Core.SharedKernel;

namespace Wallet.Domain.Transfers;

// Domain events of the Transfer saga. Ids, amounts (minor units), currencies and reason codes only. The mapper sends
// the request to screening.requests (key transferId), the outcomes to wallet.events (key: the sender's wallet) and the
// two legs' messages to wallet.transfer-legs (the credit request keyed by the recipient's customer id, its answers by
// the sender's, so each routes to the shard that acts on it).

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

/// <summary>The debit leg is done (the sender was debited into the clearing account): the recipient's shard must credit the recipient.</summary>
public sealed record TransferCreditRequestedDomainEvent : BaseDomainEvent
{
    public TransferCreditRequestedDomainEvent(
        Guid transferId, Guid senderWalletId, Guid senderCustomerId, Guid recipientWalletId, Guid recipientCustomerId,
        long amount, string currency, DateTime occurredOn)
        : base(nameof(TransferCreditRequestedDomainEvent), transferId.ToString())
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

/// <summary>The credit leg is done: the recipient's shard credited the recipient from its clearing account.</summary>
public sealed record TransferCreditedDomainEvent : BaseDomainEvent
{
    public TransferCreditedDomainEvent(
        Guid transferId, Guid senderWalletId, Guid senderCustomerId, Guid recipientWalletId, Guid recipientCustomerId,
        long amount, string currency, DateTime occurredOn)
        : base(nameof(TransferCreditedDomainEvent), transferId.ToString())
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

/// <summary>The recipient's shard refused the credit (the wallet could not receive it): the sender's shard must refund the sender.</summary>
public sealed record TransferCreditRefusedDomainEvent : BaseDomainEvent
{
    public TransferCreditRefusedDomainEvent(
        Guid transferId, Guid senderWalletId, Guid senderCustomerId, Guid recipientWalletId, Guid recipientCustomerId,
        long amount, string currency, string reasonCode, DateTime occurredOn)
        : base(nameof(TransferCreditRefusedDomainEvent), transferId.ToString())
    {
        TransferId = transferId;
        SenderWalletId = senderWalletId;
        SenderCustomerId = senderCustomerId;
        RecipientWalletId = recipientWalletId;
        RecipientCustomerId = recipientCustomerId;
        Amount = amount;
        Currency = currency;
        ReasonCode = reasonCode;
        OccurredOn = occurredOn;
    }

    public Guid TransferId { get; }

    public Guid SenderWalletId { get; }

    public Guid SenderCustomerId { get; }

    public Guid RecipientWalletId { get; }

    public Guid RecipientCustomerId { get; }

    public long Amount { get; }

    public string Currency { get; }

    public string ReasonCode { get; }
}
