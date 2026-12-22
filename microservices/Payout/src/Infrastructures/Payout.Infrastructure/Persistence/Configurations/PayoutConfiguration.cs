using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Payout.Domain.Payouts;
using PayoutAggregate = Payout.Domain.Payouts.Payout;

namespace Payout.Infrastructure.Persistence.Configurations;

/// <summary>
/// Table <c>payouts</c>: the aggregate plus the processor's lease (shadow properties <see cref="LockedBy"/>,
/// <see cref="LockedUntil"/> and <see cref="LeaseToken"/>, which the domain never sees). Two concurrency tokens: the
/// aggregate's <c>Version</c> (bumped by every change, so two changes from the same read cannot both be saved) and the
/// lease token (a save by a processor whose lease has passed to another one, or was fenced by an answer, updates no
/// row and fails).
/// </summary>
internal sealed class PayoutConfiguration : IEntityTypeConfiguration<PayoutAggregate>
{
    public const string TableName = "payouts";
    public const string LockedBy = nameof(LockedBy);
    public const string LockedUntil = nameof(LockedUntil);
    public const string LeaseToken = nameof(LeaseToken);

    public void Configure(EntityTypeBuilder<PayoutAggregate> builder)
    {
        builder.ToTable(TableName);
        builder.HasKey(payout => payout.Id);
        builder.Ignore(payout => payout.DomainEvents);
        builder.Ignore(payout => payout.IsFinal);
        builder.Ignore(payout => payout.IsAwaitingAnswer);

        builder.Property(payout => payout.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(payout => payout.WithdrawalId).HasColumnName("withdrawal_id");
        builder.Property(payout => payout.WalletId).HasColumnName("wallet_id");
        builder.Property(payout => payout.Amount).HasColumnName("amount");
        builder.Property(payout => payout.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
        builder.Property(payout => payout.BeneficiaryRef).HasColumnName("beneficiary_ref")
            .HasMaxLength(PayoutAggregate.MaxBeneficiaryRefLength).IsRequired();
        builder.Property(payout => payout.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
        builder.Property(payout => payout.Attempts).HasColumnName("attempts");
        builder.Property(payout => payout.NextAttemptAt).HasColumnName("next_attempt_at");
        builder.Property(payout => payout.BankReference).HasColumnName("bank_reference").HasMaxLength(PayoutAggregate.MaxCodeLength);
        builder.Property(payout => payout.FailureReason).HasColumnName("failure_reason").HasMaxLength(PayoutAggregate.MaxCodeLength);
        builder.Property(payout => payout.LastError).HasColumnName("last_error").HasMaxLength(PayoutAggregate.MaxCodeLength);
        builder.Property(payout => payout.OutcomeUnknown).HasColumnName("outcome_unknown");
        builder.Property(payout => payout.AnswerDueAt).HasColumnName("answer_due_at");
        builder.Property(payout => payout.CreatedAt).HasColumnName("created_at");
        builder.Property(payout => payout.UpdatedAt).HasColumnName("updated_at");
        builder.Property(payout => payout.CompletedAt).HasColumnName("completed_at");
        builder.Property(payout => payout.Version).HasColumnName("version").IsConcurrencyToken();

        builder.Property<string?>(LockedBy).HasColumnName("locked_by").HasMaxLength(128);
        builder.Property<DateTime?>(LockedUntil).HasColumnName("locked_until");
        builder.Property<Guid?>(LeaseToken).HasColumnName("lease_token").IsConcurrencyToken();

        // One payout per withdrawal: Wallet's idempotency key.
        builder.HasIndex(payout => payout.WithdrawalId).IsUnique().HasDatabaseName("ux_payouts_withdrawal_id");

        // The processor's claim scans pending payouts by due time only.
        builder.HasIndex(payout => payout.NextAttemptAt)
            .HasDatabaseName("ix_payouts_due")
            .HasFilter($"status = '{nameof(PayoutStatus.Pending)}'");
    }
}
