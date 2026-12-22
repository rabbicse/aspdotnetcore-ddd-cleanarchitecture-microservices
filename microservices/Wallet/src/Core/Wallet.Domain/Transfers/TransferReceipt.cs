using Wallet.Domain.Ledger;
using Wallet.Domain.SeedWork;
using Wallet.Domain.Wallets;

namespace Wallet.Domain.Transfers;

/// <summary>Whether the recipient's wallet received a transfer.</summary>
public enum TransferReceiptStatus
{
    /// <summary>The recipient's wallet was credited.</summary>
    Credited,

    /// <summary>The recipient's wallet could not receive it (suspended, closed, or not there): nothing was credited.</summary>
    Refused,
}

/// <summary>
/// The recipient's side of a transfer, on the recipient's shard (docs/design/11-postgres-sharding-plan.md, section 4):
/// written in the same transaction as the credit (or its refusal), keyed by the transfer id. It is the credit leg's
/// decision, so a credit request that arrives again is answered again (<see cref="AnswerAgain"/>) and never credits
/// twice, and it is where a wallet's received transfers are listed from once senders live on other shards.
/// </summary>
public sealed class TransferReceipt : AggregateRoot<Guid>
{
    /// <summary>For EF Core.</summary>
    private TransferReceipt() { }

    private TransferReceipt(
        Guid transferId, Guid senderWalletId, Guid senderCustomerId, Guid recipientWalletId, Guid recipientCustomerId,
        Money amount, bool viaClearing, TransferReceiptStatus status, string? refusalReason, DateTime now) : base(transferId)
    {
        SenderWalletId = senderWalletId;
        SenderCustomerId = senderCustomerId;
        RecipientWalletId = recipientWalletId;
        RecipientCustomerId = recipientCustomerId;
        Amount = amount;
        ViaClearing = viaClearing;
        Status = status;
        RefusalReason = refusalReason;
        DecidedOn = now;
    }

    /// <summary>The transfer's id (the receipt's id).</summary>
    public Guid TransferId => Id;

    public Guid SenderWalletId { get; private set; }

    public Guid SenderCustomerId { get; private set; }

    public Guid RecipientWalletId { get; private set; }

    public Guid RecipientCustomerId { get; private set; }

    public Money Amount { get; private set; } = Money.Zero;

    /// <summary>Whether the credit came through the shard's clearing account (the credit leg), not in one transaction.</summary>
    public bool ViaClearing { get; private set; }

    public TransferReceiptStatus Status { get; private set; }

    /// <summary>Why it was refused (<see cref="Transfer.RecipientUnavailableReason"/>); null when credited.</summary>
    public string? RefusalReason { get; private set; }

    /// <summary>When the recipient's shard credited or refused it.</summary>
    public DateTime DecidedOn { get; private set; }

    /// <summary>
    /// The credit leg, on the recipient's shard: credits <paramref name="recipient"/> if its wallet is active, and
    /// returns the posting (clearing −, recipient +) with the receipt, to add in the same unit of work, answering
    /// <see cref="TransferCreditedDomainEvent"/>. Otherwise (suspended, closed, or no such wallet here) nothing is
    /// credited and the refused receipt answers <see cref="TransferCreditRefusedDomainEvent"/>, so the sender's shard
    /// refunds the sender.
    /// </summary>
    /// <exception cref="DomainException">The request has no transfer id or no amount.</exception>
    public static (TransferReceipt Receipt, Posting? Posting) Credit(
        TransferCreditRequest request, WalletAccount? recipient, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(clock);
        if (request.TransferId == Guid.Empty || request.Amount.IsZero)
        {
            throw new DomainException("A credit request needs a transfer and an amount.");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        if (recipient is null || recipient.Id != request.RecipientWalletId || !recipient.IsActive)
        {
            var refused = new TransferReceipt(
                request.TransferId, request.SenderWalletId, request.SenderCustomerId, request.RecipientWalletId,
                request.RecipientCustomerId, request.Amount, viaClearing: true, TransferReceiptStatus.Refused,
                Transfer.RecipientUnavailableReason, now);
            refused.Answer(now);
            return (refused, null);
        }

        recipient.ReceiveTransfer(request.TransferId, request.Amount, clock);
        var credited = new TransferReceipt(
            request.TransferId, request.SenderWalletId, request.SenderCustomerId, recipient.Id, recipient.CustomerId,
            request.Amount, viaClearing: true, TransferReceiptStatus.Credited, null, now);
        credited.Answer(now);
        return (credited, Posting.TransferCredit(request.TransferId, recipient.Id, request.Amount, now));
    }

    /// <summary>
    /// The credit was asked for again (a resend, or a redelivery with a new event id): nothing is credited again; the
    /// decision is answered again (a new event id), in case the first answer was lost or is late. A receipt of a
    /// transfer settled in one transaction has no one waiting for an answer (<see cref="TransitionOutcome.AlreadyDone"/>).
    /// </summary>
    public TransitionOutcome AnswerAgain(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (!ViaClearing)
        {
            return TransitionOutcome.AlreadyDone;
        }

        Answer(clock.GetUtcNow().UtcDateTime);
        return TransitionOutcome.Applied;
    }

    /// <summary>The receipt of a transfer settled in one transaction: the recipient was credited.</summary>
    internal static TransferReceipt Credited(Transfer transfer, DateTime now) => new(
        transfer.Id, transfer.FromWalletId, transfer.SenderCustomerId, transfer.ToWalletId, transfer.RecipientCustomerId,
        transfer.Amount, viaClearing: false, TransferReceiptStatus.Credited, null, now);

    /// <summary>The receipt of a transfer settled in one transaction whose recipient could not receive it.</summary>
    internal static TransferReceipt Refused(Transfer transfer, string reason, DateTime now) => new(
        transfer.Id, transfer.FromWalletId, transfer.SenderCustomerId, transfer.ToWalletId, transfer.RecipientCustomerId,
        transfer.Amount, viaClearing: false, TransferReceiptStatus.Refused, reason, now);

    private void Answer(DateTime now)
    {
        if (Status == TransferReceiptStatus.Credited)
        {
            AddDomainEvent(new TransferCreditedDomainEvent(
                Id, SenderWalletId, SenderCustomerId, RecipientWalletId, RecipientCustomerId, Amount.MinorUnits, Amount.Currency, now));
        }
        else
        {
            AddDomainEvent(new TransferCreditRefusedDomainEvent(
                Id, SenderWalletId, SenderCustomerId, RecipientWalletId, RecipientCustomerId, Amount.MinorUnits,
                Amount.Currency, RefusalReason!, now));
        }
    }

    protected override Guid GenerateNewId() => Guid.NewGuid();
}

/// <summary>
/// What the sender's shard asks of the recipient's (<c>wallet.transfer-credit-requested.v1</c>): credit
/// <see cref="Amount"/> to <see cref="RecipientWalletId"/> for <see cref="TransferId"/>.
/// </summary>
public sealed record TransferCreditRequest(
    Guid TransferId, Guid SenderWalletId, Guid SenderCustomerId, Guid RecipientWalletId, Guid RecipientCustomerId, Money Amount);

/// <summary>Port for <see cref="TransferReceipt"/>, on the recipient's shard.</summary>
public interface ITransferReceiptRepository
{
    Task<TransferReceipt?> GetAsync(Guid transferId, CancellationToken cancellationToken);

    void Add(TransferReceipt receipt);
}
