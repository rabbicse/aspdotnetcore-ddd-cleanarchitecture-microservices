using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wallet.Application.Abstractions;
using Wallet.Application.Sharding;
using Wallet.Domain.Customers;
using Wallet.Domain.Ledger;
using Wallet.Domain.TopUps;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;
using Wallet.Domain.Withdrawals;

namespace Wallet.Infrastructure.Persistence;

/// <summary>
/// The <c>vshard smallint</c> column of every Wallet table (docs/design/11-postgres-sharding-plan.md, section 3): the
/// virtual shard of the row's customer, which logical replication row filters and post-move cleanup select on (S3).
/// A shadow property: where a row lives is storage, not domain. Rows from before sharding were backfilled by
/// migration <c>ShardReady</c> (SQL function <c>wallet_vshard(uuid)</c>, the same function as
/// <see cref="VirtualShard.Of"/>); new rows are stamped by <see cref="WalletDbContext"/> as they are added.
/// The outbox has none: a move drains it on the source before the flip. The inbox has one since S3 (nullable: rows
/// from before have none), the virtual shard of the message it records, so a move takes it along.
/// </summary>
internal static class VirtualShardColumn
{
    public const string Property = "VShard";
    public const string Column = "vshard";

    public static void HasVirtualShard<T>(this EntityTypeBuilder<T> builder)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Property<short>(Property).HasColumnName(Column);
    }

    /// <summary>
    /// Stamps every added row that has the column: a customer's row by its customer id (a transfer by its sender's, a
    /// receipt by its recipient's); a hold, a ledger line or an idempotency key by the aggregate it belongs to (tracked
    /// in the same unit of work); an external ledger line (card gateway, bank, clearing) by the wallet line of its
    /// posting.
    /// </summary>
    /// <exception cref="InvalidOperationException">A row's shard cannot be told (a bug: its owner is not in the unit of work).</exception>
    /// <param name="tracker">The unit of work.</param>
    /// <param name="routed">The virtual shard the scope was routed by, if known: the shard of an inbox row.</param>
    public static void Stamp(ChangeTracker tracker, VirtualShard? routed = null)
    {
        ArgumentNullException.ThrowIfNull(tracker);
        var added = tracker.Entries()
            .Where(entry => entry.State == EntityState.Added && entry.Metadata.FindProperty(Property) is not null)
            .ToList();
        if (added.Count == 0)
        {
            return;
        }

        var inboxes = added.Where(entry => entry.Entity is InboxMessage).ToList();
        added.RemoveAll(entry => entry.Entity is InboxMessage);

        // The aggregates of this unit of work, whatever their state: what holds, lines and keys belong to.
        var owners = new Dictionary<Guid, short>();
        foreach (var entry in tracker.Entries())
        {
            if (OwnShard(entry.Entity) is { } own && OwnerId(entry.Entity) is { } id)
            {
                owners[id] = own;
            }
        }

        var external = new List<EntityEntry>();
        foreach (var entry in added)
        {
            var shard = OwnShard(entry.Entity) ?? entry.Entity switch
            {
                Hold hold => Owned(owners, hold.WalletId),
                LedgerEntry { WalletId: { } walletId } => Owned(owners, walletId),
                LedgerEntry => null,
                IdempotencyRecord record => OfKey(owners, record),
                _ => null,
            };

            if (shard is { } value)
            {
                entry.Property(Property).CurrentValue = value;
            }
            else if (entry.Entity is LedgerEntry)
            {
                external.Add(entry);
            }
            else
            {
                throw Unknown(entry);
            }
        }

        foreach (var entry in external)
        {
            var line = (LedgerEntry)entry.Entity;
            var walletLine = added.FirstOrDefault(other =>
                other.Entity is LedgerEntry { WalletId: not null } sibling && sibling.PostingId == line.PostingId)
                ?? throw Unknown(entry);
            entry.Property(Property).CurrentValue = walletLine.Property(Property).CurrentValue;
        }

        // An inbox row last: the message's virtual shard (its key's), else the one of the rows the handler touched.
        foreach (var inbox in inboxes)
        {
            inbox.Property(Property).CurrentValue = routed is { } shard ? (short)shard.Value : Touched(tracker);
        }
    }

    /// <summary>The virtual shards of the rows this unit of work adds, changes or deletes (those that have the column).</summary>
    public static IEnumerable<short> Changed(ChangeTracker tracker)
    {
        ArgumentNullException.ThrowIfNull(tracker);
        foreach (var entry in tracker.Entries())
        {
            if (entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted
                && entry.Metadata.FindProperty(Property) is not null
                && entry.Property(Property).CurrentValue is short shard)
            {
                yield return shard;
            }
        }
    }

    // The virtual shard of the customer rows the unit of work touched (one handler, one customer); null if none or several.
    private static short? Touched(ChangeTracker tracker)
    {
        var shards = tracker.Entries()
            .Where(entry => entry.Entity is not InboxMessage && entry.Metadata.FindProperty(Property) is not null)
            .Select(entry => entry.Property(Property).CurrentValue)
            .OfType<short>()
            .Distinct()
            .Take(2)
            .ToList();
        return shards.Count == 1 ? shards[0] : null;
    }

    // A row that carries its customer.
    private static short? OwnShard(object entity) => entity switch
    {
        VerifiedCustomer customer => Of(customer.Id),
        WalletAccount wallet => Of(wallet.CustomerId),
        Transfer transfer => Of(transfer.SenderCustomerId),
        TopUp topUp => Of(topUp.CustomerId),
        Withdrawal withdrawal => Of(withdrawal.CustomerId),
        TransferReceipt receipt => Of(receipt.RecipientCustomerId),
        _ => null,
    };

    private static Guid? OwnerId(object entity) => entity switch
    {
        WalletAccount wallet => wallet.Id,
        Transfer transfer => transfer.Id,
        TopUp topUp => topUp.Id,
        Withdrawal withdrawal => withdrawal.Id,
        _ => null,
    };

    // An idempotency key: the shard of what it created, else of the wallet its key is scoped to ("operation:wallet:key").
    private static short? OfKey(Dictionary<Guid, short> owners, IdempotencyRecord record)
    {
        if (record.ResourceId is { } resourceId && (Owned(owners, resourceId) ?? Inside(resourceId)) is { } created)
        {
            return created;
        }

        var parts = record.Key.Split(':', 3);
        return parts.Length == 3 && Guid.TryParse(parts[1], out var walletId) ? Owned(owners, walletId) ?? Inside(walletId) : null;
    }

    private static short Of(Guid customerId) => (short)VirtualShard.Of(customerId).Value;

    private static short? Owned(Dictionary<Guid, short> owners, Guid id) => owners.TryGetValue(id, out var shard) ? shard : null;

    private static short? Inside(Guid id) => ShardedId.TryGetShard(id, out var shard) ? (short)shard.Value : null;

    private static InvalidOperationException Unknown(EntityEntry entry) =>
        new($"The virtual shard of a new {entry.Metadata.ClrType.Name} row is unknown: its owner is not in the unit of work.");
}
