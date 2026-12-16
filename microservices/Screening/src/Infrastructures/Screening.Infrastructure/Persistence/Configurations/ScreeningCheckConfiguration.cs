using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Screening.Domain.ScreeningChecks;

namespace Screening.Infrastructure.Persistence.Configurations;

/// <summary>
/// Table <c>screening_checks</c>: one row per check, snake_case like the outbox and inbox tables. Enums are stored by
/// name. Two unique indexes back the idempotency rules: one check per requesting event, and one per transfer.
/// </summary>
internal sealed class ScreeningCheckConfiguration : IEntityTypeConfiguration<ScreeningCheck>
{
    public const string TableName = "screening_checks";

    public void Configure(EntityTypeBuilder<ScreeningCheck> builder)
    {
        builder.ToTable(TableName);

        builder.HasKey(check => check.Id);
        builder.Property(check => check.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Ignore(check => check.DomainEvents);
        builder.Ignore(check => check.IsFlagged);

        builder.Property(check => check.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(check => check.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(check => check.ReasonCode).HasColumnName("reason_code").HasMaxLength(64);

        builder.Property(check => check.CustomerId).HasColumnName("customer_id");
        // Personal data (customer checks only): see the retention policy in the README.
        builder.Property(check => check.ScreenedName).HasColumnName("screened_name").HasMaxLength(ScreenedName.MaxLength);
        builder.Property(check => check.NameErasedOnUtc).HasColumnName("name_erased_on_utc");

        builder.Property(check => check.TransferId).HasColumnName("transfer_id");
        builder.Property(check => check.SenderCustomerId).HasColumnName("sender_customer_id");
        builder.Property(check => check.RecipientCustomerId).HasColumnName("recipient_customer_id");
        builder.Property(check => check.Amount).HasColumnName("amount");
        builder.Property(check => check.Currency).HasColumnName("currency").HasMaxLength(3);

        builder.Property(check => check.SourceEventId).HasColumnName("source_event_id").IsRequired();
        builder.Property(check => check.RequestedOnUtc).HasColumnName("requested_on_utc").IsRequired();
        builder.Property(check => check.ScreenedOnUtc).HasColumnName("screened_on_utc").IsRequired();

        // A redelivered request finds the check it already produced.
        builder.HasIndex(check => check.SourceEventId).IsUnique().HasDatabaseName("ux_screening_checks_source_event_id");

        // A transfer is screened once, even if Wallet asks again under another event id.
        builder.HasIndex(check => check.TransferId)
            .IsUnique()
            .HasFilter("transfer_id IS NOT NULL")
            .HasDatabaseName("ux_screening_checks_transfer_id");

        // The customer's latest check (transfer screening, GET ?customerId=).
        builder.HasIndex(check => new { check.CustomerId, check.ScreenedOnUtc })
            .HasDatabaseName("ix_screening_checks_customer_id_screened_on_utc");
    }
}
