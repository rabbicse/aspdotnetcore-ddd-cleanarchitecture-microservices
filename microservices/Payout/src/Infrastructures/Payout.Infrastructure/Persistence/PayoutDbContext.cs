using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;

namespace Payout.Infrastructure.Persistence;

/// <summary>
/// Payout's write model on PostgreSQL (database <c>payout</c>). Holds the transactional outbox (integration events
/// waiting for the relay) and the idempotent inbox (events Payout.Worker has handled), both from Mehedi.EventBus.Outbox.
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

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        base.OnModelCreating(modelBuilder);

        // TODO(payout): the aggregates' configurations (IEntityTypeConfiguration in this assembly, applied with
        //   modelBuilder.ApplyConfigurationsFromAssembly), each ignoring the in-memory DomainEvents of BaseEntity.

        // outbox_messages: staged in the same transaction as the change, published to Kafka by the relay.
        // inbox_messages: the ids of the events Payout.Worker has handled, written in the handler's transaction.
        modelBuilder.AddOutboxMessages();
        modelBuilder.AddInboxMessages();
    }
}
