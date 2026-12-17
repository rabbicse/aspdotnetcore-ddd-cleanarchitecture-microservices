using Mehedi.Core.SharedKernel;
using Wallet.Domain.SeedWork;

namespace Wallet.Domain.Wallets;

/// <summary>Why money is on hold: the saga that placed it.</summary>
public enum HoldReason
{
    /// <summary>A P2P transfer waiting for screening (ReasonId = transfer id).</summary>
    Transfer,

    /// <summary>A withdrawal waiting for the bank (ReasonId = withdrawal id).</summary>
    Withdrawal,
}

public enum HoldStatus
{
    /// <summary>The money is reserved: it counts against the available balance, not the balance.</summary>
    Open,

    /// <summary>The money left the wallet: the balance was debited.</summary>
    Captured,

    /// <summary>Compensation: the reservation was lifted, nothing left the wallet.</summary>
    Released,
}

/// <summary>
/// Money reserved on a wallet while a saga waits (screening, the bank). Part of the <see cref="WalletAccount"/>
/// aggregate: only the wallet places, captures or releases it.
/// </summary>
public sealed class Hold : BaseEntity<Guid>
{
    /// <summary>For EF Core.</summary>
    private Hold() { }

    internal Hold(Guid id, Guid walletId, Money amount, HoldReason reason, Guid reasonId, DateTime createdOn) : base(id)
    {
        WalletId = walletId;
        Amount = amount;
        Reason = reason;
        ReasonId = reasonId;
        Status = HoldStatus.Open;
        CreatedOn = createdOn;
    }

    public Guid WalletId { get; private set; }

    public Money Amount { get; private set; } = Money.Zero;

    public HoldReason Reason { get; private set; }

    /// <summary>The id of the transfer or withdrawal that placed it.</summary>
    public Guid ReasonId { get; private set; }

    public HoldStatus Status { get; private set; }

    public DateTime CreatedOn { get; private set; }

    /// <summary>When it was captured or released; null while open.</summary>
    public DateTime? ClosedOn { get; private set; }

    public bool IsOpen => Status == HoldStatus.Open;

    internal void Capture(DateTime now) => Close(HoldStatus.Captured, now);

    internal void Release(DateTime now) => Close(HoldStatus.Released, now);

    private void Close(HoldStatus status, DateTime now)
    {
        if (!IsOpen)
        {
            throw new DomainException($"The hold is already {Status.ToString().ToLowerInvariant()}.");
        }

        Status = status;
        ClosedOn = now;
    }

    protected override Guid GenerateNewId() => Guid.NewGuid();
}
