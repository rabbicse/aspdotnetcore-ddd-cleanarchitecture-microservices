using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using PayoutAggregate = Payout.Domain.Payouts.Payout;

namespace Payout.Infrastructure.Persistence;

/// <summary>
/// Payout's write model on PostgreSQL (database <c>payout</c>): table <c>payouts</c> (the aggregate, which doubles as
/// the processor's work queue). Holds the transactional outbox (integration events waiting for the relay, the bank
/// requests among them) and the idempotent inbox (events Payout.Worker has handled), both from Mehedi.EventBus.Outbox.
/// The fake bank and its memory live in the Partners service, reached only through Kafka.
/// </summary>
/// <remarks>
/// Every model change needs a migration (<c>dotnet ef migrations add &lt;Name&gt; --project src/Infrastructures/Payout.Infrastructure
/// --startup-project src/Presentation/Payout.API --output-dir Persistence/Migrations</c>).
/// </remarks>
public class PayoutDbContext : DbContext
{
    public PayoutDbContext(DbContextOptions<PayoutDbContext> options) : base(options) { }

    /// <summary>For derived contexts (tests).</summary>
    protected PayoutDbContext(DbContextOptions options) : base(options) { }

    /// <summary>The payouts, one per withdrawal.</summary>
    public DbSet<PayoutAggregate> Payouts => Set<PayoutAggregate>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        base.OnModelCreating(modelBuilder);

        // The aggregates' configurations (IEntityTypeConfiguration in this assembly), each ignoring the in-memory
        // DomainEvents of BaseEntity.
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PayoutDbContext).Assembly);

        // outbox_messages: staged in the same transaction as the change, published to Kafka by the relay.
        // inbox_messages: the ids of the events Payout.Worker has handled, written in the handler's transaction.
        modelBuilder.AddOutboxMessages();
        modelBuilder.AddInboxMessages();
    }
}
