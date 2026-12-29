using System.Data.Common;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Wallet.Application.Abstractions;
using Wallet.Application.Sharding;
using Wallet.Domain.Customers;
using Wallet.Domain.Ledger;
using Wallet.Domain.TopUps;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;
using Wallet.Domain.Withdrawals;
using Wallet.Infrastructure.Sharding;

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
    private readonly ShardSession? _session;

    public WalletDbContext(DbContextOptions<WalletDbContext> options) : base(options) { }

    /// <summary>
    /// The context of a scope routed by <paramref name="session"/> (S3): it reads only the rows of the virtual shards
    /// the scope's shard holds, and refuses to save a change of a frozen one or of one held elsewhere.
    /// </summary>
    public WalletDbContext(DbContextOptions<WalletDbContext> options, ShardSession session) : base(options) => _session = session;

    /// <summary>For derived contexts (tests).</summary>
    protected WalletDbContext(DbContextOptions options) : base(options) { }

    /// <summary>
    /// The virtual shards this context sees (the query filter of every table with a <c>vshard</c> column): those of
    /// the scope's shard in the scope's map; null (all rows) without a session or when the shard holds all 64.
    /// </summary>
    public short[]? VisibleVShards => _session?.VisibleVShards;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        base.OnModelCreating(modelBuilder);

        modelBuilder.ApplyConfigurationsFromAssembly(typeof(WalletDbContext).Assembly);

        // outbox_messages: staged in the same transaction as the change, published to Kafka by the relay.
        // inbox_messages: the ids of the events Wallet.Worker has handled, written in the handler's transaction.
        modelBuilder.AddOutboxMessages();
        modelBuilder.AddInboxMessages();

        // S3: an inbox row carries the virtual shard of the message it records (null for rows from before), so a move
        // takes it along and a redelivery after the move is still recognised on the new shard.
        modelBuilder.Entity<InboxMessage>(inbox =>
        {
            inbox.Property<short?>(VirtualShardColumn.Property).HasColumnName(VirtualShardColumn.Column);
            inbox.HasIndex(VirtualShardColumn.Property);
        });

        // S3: a shard reads only the rows of the virtual shards it holds now. A move copies a virtual shard's rows to
        // the target and deletes the source's copy only after the flip; until then the copy left behind is invisible.
        Visible<VerifiedCustomer>(modelBuilder);
        Visible<WalletAccount>(modelBuilder);
        Visible<Hold>(modelBuilder);
        Visible<LedgerEntry>(modelBuilder);
        Visible<Transfer>(modelBuilder);
        Visible<TransferReceipt>(modelBuilder);
        Visible<TopUp>(modelBuilder);
        Visible<Withdrawal>(modelBuilder);
        Visible<IdempotencyRecord>(modelBuilder);
    }

    private void Visible<T>(ModelBuilder modelBuilder)
        where T : class =>
        modelBuilder.Entity<T>().HasQueryFilter(row =>
            VisibleVShards == null || VisibleVShards.Contains(EF.Property<short>(row, VirtualShardColumn.Property)));

    // Every row added is stamped with its virtual shard first (VirtualShardColumn), whoever saves: the unit of work,
    // or the inbox filter around a consumer.
    // Then (S3) the scope's session checks that no changed row is of a frozen virtual shard, or of one its shard does
    // not hold; the database's fence (trigger, SQLSTATE WR503) is the last line and becomes the same ShardFrozenException.
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        BeforeSave();
        try
        {
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }
        catch (DbUpdateException exception) when (IsFenced(exception))
        {
            throw Fenced(exception);
        }
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        BeforeSave();
        try
        {
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException exception) when (IsFenced(exception))
        {
            throw Fenced(exception);
        }
    }

    private void BeforeSave()
    {
        VirtualShardColumn.Stamp(ChangeTracker, _session?.RoutedVirtualShard);
        _session?.EnsureWritable(VirtualShardColumn.Changed(ChangeTracker));
    }

    /// <summary>Whether the database refused the change because its virtual shard is fenced for a move (S3).</summary>
    internal static bool IsFenced(Exception exception) =>
        exception is DbException { SqlState: ShardCatalogSchema.FencedSqlState }
        || exception.InnerException is DbException { SqlState: ShardCatalogSchema.FencedSqlState };

    private static ShardFrozenException Fenced(Exception exception) =>
        new("The data is being moved to another database; retry in a moment.", exception);
}
