using Wallet.Domain.Wallets;

namespace Wallet.Domain.UnitTests;

/// <summary>A clock that always reports the same instant, so times are deterministic.</summary>
internal sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    public static readonly DateTimeOffset Default = new(2026, 12, 16, 9, 30, 0, TimeSpan.Zero);

    public FixedTimeProvider() : this(Default) { }

    public DateTimeOffset Now { get; set; } = utcNow;

    public override DateTimeOffset GetUtcNow() => Now;
}

internal static class Wallets
{
    /// <summary>An open wallet with <paramref name="balance"/> topped up and its events cleared.</summary>
    public static WalletAccount WithBalance(long balance, TimeProvider clock)
    {
        var wallet = WalletAccount.Open(Guid.NewGuid(), Guid.NewGuid(), clock, verifiedOn: clock.GetUtcNow().UtcDateTime);
        if (balance > 0)
        {
            wallet.TopUp(Guid.NewGuid(), Money.Of(balance), clock);
        }

        wallet.ClearDomainEvents();
        return wallet;
    }
}
