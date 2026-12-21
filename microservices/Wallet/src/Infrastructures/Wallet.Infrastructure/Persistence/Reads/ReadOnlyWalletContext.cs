using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Wallet.Infrastructure.Persistence.Reads;

/// <summary>
/// The read side's <see cref="WalletDbContext"/>: the same model on the read connection (the standby), registered as
/// a keyed scoped service (<see cref="ServiceKey"/>) so EF's tools still find one context type. It tracks nothing and
/// cannot save: a standby refuses writes anyway, and this makes the mistake fail in tests too.
/// </summary>
public static class ReadOnlyWalletContext
{
    /// <summary>The DI key of the read context.</summary>
    public const string ServiceKey = "wallet-read";

    /// <summary>No tracking, and every <c>SaveChanges</c> throws <see cref="InvalidOperationException"/>.</summary>
    public static DbContextOptionsBuilder<WalletDbContext> AsReadOnly(this DbContextOptionsBuilder<WalletDbContext> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .AddInterceptors(RefuseSaveChanges.Instance);
    }

    private sealed class RefuseSaveChanges : SaveChangesInterceptor
    {
        public static readonly RefuseSaveChanges Instance = new();

        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result) =>
            throw Refused();

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            throw Refused();

        private static InvalidOperationException Refused() =>
            new("The read context is read-only: commands save through the write context on the primary.");
    }
}
