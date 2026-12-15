using KYC.EventDriven.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace KYC.Write.MsSql.Infrastructure.Outbox;

public static class OutboxModelBuilderExtensions
{
    /// <summary>Maps the <c>OutboxMessages</c> table. Call from <c>OnModelCreating</c>, then add a migration.</summary>
    public static ModelBuilder AddOutboxMessages(this ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.ToTable("OutboxMessages");
            entity.HasKey(message => message.Id);
            entity.Property(message => message.Id).ValueGeneratedNever();
            entity.Property(message => message.Name).HasMaxLength(OutboxMessage.MaxNameLength).IsRequired();
            entity.Property(message => message.Payload).IsRequired();
            entity.Property(message => message.LastError).HasMaxLength(OutboxMessage.MaxErrorLength);

            // W3C trace context of the operation that staged the event (migration OutboxTraceContext).
            entity.Property(message => message.TraceParent).HasMaxLength(OutboxMessage.MaxTraceParentLength);
            entity.Property(message => message.TraceState).HasMaxLength(OutboxMessage.MaxTraceStateLength);

            // The relay's query: unpublished, due, oldest first.
            entity.HasIndex(message => new { message.PublishedOnUtc, message.DeadLetteredOnUtc, message.NextAttemptOnUtc })
                .HasDatabaseName("IX_OutboxMessages_Due");
        });

        return modelBuilder;
    }
}
