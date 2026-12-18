using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KYC.Write.Infrastructure.EventSourcing.Publishing;

/// <summary>
/// How far a subscription to the event store got, and which replica runs it (table
/// <c>event_subscription_checkpoints</c>). Updated in the same transaction as the outbox messages the subscription
/// staged, so an event is staged once per checkpoint.
/// </summary>
public sealed class SubscriptionCheckpoint
{
    public required string Name { get; init; }

    /// <summary>The <c>$all</c> commit position of the last handled event; null: from the beginning.</summary>
    public long? CommitPosition { get; set; }

    /// <summary>The <c>$all</c> prepare position of the last handled event.</summary>
    public long? PreparePosition { get; set; }

    /// <summary>The replica holding the lease, or null.</summary>
    public string? LeaseOwner { get; set; }

    /// <summary>When the lease ends unless it is renewed (UTC).</summary>
    public DateTime? LeaseUntil { get; set; }

    /// <summary>When the row last changed (UTC): a stale value means the publisher is not running.</summary>
    public DateTime UpdatedOn { get; set; }

    public GlobalPosition? Position =>
        CommitPosition is { } commit && PreparePosition is { } prepare
            ? new GlobalPosition((ulong)commit, (ulong)prepare)
            : null;
}

/// <summary>Maps <see cref="SubscriptionCheckpoint"/>.</summary>
public sealed class SubscriptionCheckpointConfiguration : IEntityTypeConfiguration<SubscriptionCheckpoint>
{
    public const int NameMaxLength = 100;

    public void Configure(EntityTypeBuilder<SubscriptionCheckpoint> builder)
    {
        builder.ToTable("event_subscription_checkpoints");
        builder.HasKey(checkpoint => checkpoint.Name);
        builder.Property(checkpoint => checkpoint.Name).HasColumnName("name").HasMaxLength(NameMaxLength).IsUnicode(false);
        builder.Property(checkpoint => checkpoint.CommitPosition).HasColumnName("commit_position");
        builder.Property(checkpoint => checkpoint.PreparePosition).HasColumnName("prepare_position");
        builder.Property(checkpoint => checkpoint.LeaseOwner).HasColumnName("lease_owner").HasMaxLength(NameMaxLength).IsUnicode(false);
        builder.Property(checkpoint => checkpoint.LeaseUntil).HasColumnName("lease_until");
        builder.Property(checkpoint => checkpoint.UpdatedOn).HasColumnName("updated_on");
        builder.Ignore(checkpoint => checkpoint.Position);
    }
}
