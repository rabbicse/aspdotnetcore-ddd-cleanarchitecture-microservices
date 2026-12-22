using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Screening.Domain.ScreeningChecks;

namespace Screening.Infrastructure.Persistence.Configurations;

/// <summary>
/// Table <c>screening_checks</c>: one row per check, snake_case like the outbox and inbox tables. Enums are stored by
/// name. Three unique indexes back the idempotency rules: one check per requesting event, one per transfer, and one per
/// customer and version of their details.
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
        builder.Ignore(check => check.TransferAmount); // Money, computed from amount and currency

        builder.Property(check => check.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(check => check.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(check => check.ReasonCode).HasColumnName("reason_code").HasMaxLength(64);

        builder.Property(check => check.CustomerId).HasColumnName("customer_id");
        // Personal data (customer checks only): see the retention policy in the README. Erasing it (ForgetName) is the
        // only change a check ever gets, so it is the aggregate's concurrency token: UPDATE ... WHERE screened_name =
        // <as loaded>, and a second erasure of the same name (two purge replicas, or the purge racing a customer
        // deletion) writes nothing and fails with ConcurrencyConflictException instead of a second CDC change.
        builder.Property(check => check.ScreenedName)
            .HasColumnName("screened_name")
            .HasMaxLength(ScreenedName.MaxLength)
            .IsConcurrencyToken();
        builder.Property(check => check.NameErasedOnUtc).HasColumnName("name_erased_on_utc");

        // Flagged customer checks: the sanctions entry matched (an id of the list) and the rule's score.
        builder.Property(check => check.MatchedSanctionsEntryId).HasColumnName("matched_sanctions_entry_id");
        builder.Property(check => check.MatchScore).HasColumnName("match_score");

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

        // One check per version of a customer's details (KYC's occurred-on), even if KYC publishes the change twice
        // under two event ids. Also serves the customer's latest check (transfer screening, GET ?customerId=).
        builder.HasIndex(check => new { check.CustomerId, check.RequestedOnUtc })
            .IsUnique()
            .HasFilter("customer_id IS NOT NULL")
            .HasDatabaseName("ux_screening_checks_customer_id_requested_on_utc");

        // The name purge (NameRetentionPolicy): only checks that still hold a name, oldest first. Shrinks as names
        // are erased, so the purge's query stays cheap however long the table gets.
        builder.HasIndex(check => check.ScreenedOnUtc)
            .HasFilter("screened_name IS NOT NULL")
            .HasDatabaseName("ix_screening_checks_name_retention");
    }
}
