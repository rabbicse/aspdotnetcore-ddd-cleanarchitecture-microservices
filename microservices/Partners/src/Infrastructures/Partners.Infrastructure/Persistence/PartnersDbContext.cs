using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Partners.Domain.BankPayments;
using Partners.Domain.CardCharges;

namespace Partners.Infrastructure.Persistence;

/// <summary>
/// Partners' write model on PostgreSQL (database <c>partners</c>): the fakes' durable memory, one schema each
/// (<c>fake_card.charges</c>, <c>fake_bank.payments</c>), plus the transactional outbox (answers waiting for the relay)
/// and the idempotent inbox (requests Partners.Worker has handled), both from Mehedi.EventBus.Outbox.
/// </summary>
/// <remarks>
/// Every model change needs a migration (<c>dotnet ef migrations add &lt;Name&gt; --project src/Infrastructures/Partners.Infrastructure
/// --startup-project src/Presentation/Partners.Worker --output-dir Persistence/Migrations</c>).
/// </remarks>
public class PartnersDbContext : DbContext
{
    public PartnersDbContext(DbContextOptions<PartnersDbContext> options) : base(options) { }

    /// <summary>For derived contexts (tests).</summary>
    protected PartnersDbContext(DbContextOptions options) : base(options) { }

    /// <summary>The fake card gateway's charges, one per top-up id.</summary>
    public DbSet<CardCharge> CardCharges => Set<CardCharge>();

    /// <summary>The fake bank's payments, one per idempotency key (payout id).</summary>
    public DbSet<BankPayment> BankPayments => Set<BankPayment>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        base.OnModelCreating(modelBuilder);

        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PartnersDbContext).Assembly);

        // outbox_messages: staged in the same transaction as the change, published to Kafka by the relay.
        // inbox_messages: the ids of the requests Partners.Worker has handled, written in the handler's transaction.
        modelBuilder.AddOutboxMessages();
        modelBuilder.AddInboxMessages();
    }
}
