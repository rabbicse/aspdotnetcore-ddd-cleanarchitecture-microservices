using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;

namespace Wallet.Infrastructure.Persistence;

/// <summary>
/// Wallet's write model on PostgreSQL (database <c>wallet</c>): verified customers, wallets and their holds, the
/// ledger, the transfer and withdrawal sagas and the idempotency keys (configurations in
/// <c>Persistence/Configurations</c>), plus the transactional outbox (integration events waiting for the relay) and the
/// idempotent inbox (events Wallet.Worker has handled), both from Mehedi.EventBus.Outbox.
/// </summary>
/// <remarks>
/// Every model change needs a migration (<c>dotnet ef migrations add &lt;Name&gt; --project src/Infrastructures/Wallet.Infrastructure
/// --startup-project src/Presentation/Wallet.API --output-dir Persistence/Migrations</c>).
/// </remarks>
public class WalletDbContext : DbContext
{
    public WalletDbContext(DbContextOptions<WalletDbContext> options) : base(options) { }

    /// <summary>For derived contexts (tests).</summary>
    protected WalletDbContext(DbContextOptions options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        base.OnModelCreating(modelBuilder);

        modelBuilder.ApplyConfigurationsFromAssembly(typeof(WalletDbContext).Assembly);

        // outbox_messages: staged in the same transaction as the change, published to Kafka by the relay.
        // inbox_messages: the ids of the events Wallet.Worker has handled, written in the handler's transaction.
        modelBuilder.AddOutboxMessages();
        modelBuilder.AddInboxMessages();
    }
}
