using Mehedi.Core.SharedKernel;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Wallet.Application.Abstractions;
using Wallet.Application.Abstractions.Identity;
using Wallet.Domain.Customers;
using Wallet.Domain.Ledger;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;
using Wallet.Domain.Withdrawals;

namespace Wallet.Application.UnitTests;

/// <summary>A clock that always reports the same instant, so times are deterministic.</summary>
internal sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    public static readonly DateTimeOffset Default = new(2026, 12, 16, 9, 30, 0, TimeSpan.Zero);

    public FixedTimeProvider() : this(Default) { }

    public override DateTimeOffset GetUtcNow() => utcNow;
}

/// <summary>Substitutes for every port, with an in-memory idempotency store that behaves like the table.</summary>
internal sealed class Ports
{
    public FixedTimeProvider Clock { get; } = new();

    public IWalletRepository Wallets { get; } = Substitute.For<IWalletRepository>();

    public IVerifiedCustomerRepository Customers { get; } = Substitute.For<IVerifiedCustomerRepository>();

    public ITransferRepository Transfers { get; } = Substitute.For<ITransferRepository>();

    public IWithdrawalRepository Withdrawals { get; } = Substitute.For<IWithdrawalRepository>();

    public ILedger Ledger { get; } = Substitute.For<ILedger>();

    public InMemoryIdempotencyStore Idempotency { get; } = new();

    public ICardGateway CardGateway { get; } = Substitute.For<ICardGateway>();

    public IUnitOfWork UnitOfWork { get; } = Substitute.For<IUnitOfWork>();

    /// <summary>The caller of the use case: the service itself (full access) unless a test signs someone in.</summary>
    public TestCaller Caller { get; } = new();

    public Ports()
    {
        UnitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).Returns(true);
        CardGateway.ChargeAsync(Arg.Any<Guid>(), Arg.Any<long>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => new CardCharge(true, $"ref-{call.ArgAt<Guid>(0)}"));
    }

    /// <summary>An open wallet with a balance (owned by <paramref name="ownerId"/>), known to the wallet repository.</summary>
    public WalletAccount Wallet(long balance = 0, string? ownerId = null)
    {
        var wallet = WalletAccount.Open(Guid.NewGuid(), Guid.NewGuid(), Clock, ownerId);
        if (balance > 0)
        {
            wallet.TopUp(Guid.NewGuid(), Money.Of(balance), Clock);
        }

        wallet.ClearDomainEvents();
        Wallets.GetAsync(wallet.Id, Arg.Any<CancellationToken>()).Returns(wallet);
        Wallets.GetByCustomerIdAsync(wallet.CustomerId, Arg.Any<CancellationToken>()).Returns(wallet);
        return wallet;
    }

    /// <summary>The unit of work fails the next save with a concurrency conflict.</summary>
    public void ConflictOnSave() =>
        UnitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>())
            .Returns<bool>(_ => throw new ConcurrencyConflictException("conflict"));

    internal static NullLogger<T> Log<T>() => NullLogger<T>.Instance;
}

/// <summary>
/// A configurable <see cref="ICurrentCaller"/>: by default the service itself (full access); <see cref="Customer"/>,
/// <see cref="Reader"/> and <see cref="Operator"/> sign a user in.
/// </summary>
internal sealed class TestCaller : ICurrentCaller
{
    public string? Subject { get; private set; }

    public bool IsOperator { get; private set; } = true;

    public bool CanOperateAnyWallet { get; private set; } = true;

    /// <summary>A customer: only their own wallets.</summary>
    public TestCaller Customer(string subject) => Set(subject, isOperator: false, canOperate: false);

    /// <summary>An operator with <c>wallet:read</c>: reads every wallet, moves money only in their own.</summary>
    public TestCaller Reader(string subject) => Set(subject, isOperator: true, canOperate: false);

    /// <summary>An operator with <c>wallet:operate</c>: everything.</summary>
    public TestCaller Operator(string subject) => Set(subject, isOperator: true, canOperate: true);

    private TestCaller Set(string subject, bool isOperator, bool canOperate)
    {
        Subject = subject;
        IsOperator = isOperator;
        CanOperateAnyWallet = canOperate;
        return this;
    }
}

/// <summary>Like the <c>idempotency_keys</c> table, but records become visible only when the unit of work "saves".</summary>
internal sealed class InMemoryIdempotencyStore : IIdempotencyStore
{
    public Dictionary<string, IdempotencyRecord> Saved { get; } = [];

    public List<IdempotencyRecord> Staged { get; } = [];

    public Task<IdempotencyRecord?> FindAsync(string key, CancellationToken cancellationToken) =>
        Task.FromResult(Saved.GetValueOrDefault(key));

    public void Add(IdempotencyRecord record) => Staged.Add(record);

    public void Commit()
    {
        Staged.ForEach(record => Saved[record.Key] = record);
        Staged.Clear();
    }
}
