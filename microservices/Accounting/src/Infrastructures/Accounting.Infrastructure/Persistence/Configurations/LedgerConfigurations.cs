using Accounting.Domain.Accounts;
using Accounting.Domain.Journal;
using Accounting.Domain.Settlements;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Accounting.Infrastructure.Persistence.Configurations;

/// <summary>Table <c>accounts</c>: the chart of accounts, seeded from <see cref="ChartOfAccounts.All"/>.</summary>
internal sealed class AccountConfiguration : IEntityTypeConfiguration<Account>
{
    public void Configure(EntityTypeBuilder<Account> builder)
    {
        builder.ToTable("accounts");
        builder.HasKey(account => account.Code);
        builder.Ignore(account => account.NormalSide);
        builder.Property(account => account.Code).HasColumnName("code").HasMaxLength(32);
        builder.Property(account => account.Number).HasColumnName("number");
        builder.Property(account => account.Name).HasColumnName("name").HasMaxLength(64).IsRequired();
        builder.Property(account => account.Type).HasColumnName("type").HasConversion<string>().HasMaxLength(16);
        builder.Property(account => account.Description).HasColumnName("description").HasMaxLength(200).IsRequired();
        builder.HasIndex(account => account.Number).IsUnique().HasDatabaseName("ux_accounts_number");
        builder.HasData(ChartOfAccounts.All.Select(account => new
        {
            account.Code,
            account.Number,
            account.Name,
            account.Type,
            account.Description,
        }));
    }
}

/// <summary>
/// Table <c>journal_entries</c>. The business key (kind, source id) is unique: one entry per fact. A reversal's key is
/// (reversal, reversed entry id), so an entry is reversed at most once.
/// </summary>
internal sealed class JournalEntryConfiguration : IEntityTypeConfiguration<JournalEntry>
{
    public void Configure(EntityTypeBuilder<JournalEntry> builder)
    {
        builder.ToTable("journal_entries", table =>
        {
            table.HasCheckConstraint("ck_journal_entries_amount", "amount > 0");
        });
        builder.HasKey(entry => entry.Id);
        builder.Ignore(entry => entry.DomainEvents);

        builder.Property(entry => entry.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(entry => entry.Kind).HasColumnName("kind").HasMaxLength(32).IsRequired();
        builder.Property(entry => entry.SourceId).HasColumnName("source_id");
        builder.Property(entry => entry.SourceEvent).HasColumnName("source_event").HasMaxLength(JournalEntry.MaxNameLength).IsRequired();
        builder.Property(entry => entry.SourceEventId).HasColumnName("source_event_id");
        builder.Property(entry => entry.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
        builder.Property(entry => entry.Amount).HasColumnName("amount");
        builder.Property(entry => entry.EffectiveAt).HasColumnName("effective_at");
        builder.Property(entry => entry.RecordedAt).HasColumnName("recorded_at");
        builder.Property(entry => entry.Description).HasColumnName("description").HasMaxLength(JournalEntry.MaxDescriptionLength).IsRequired();
        builder.Property(entry => entry.PostedBy).HasColumnName("posted_by").HasMaxLength(JournalEntry.MaxNameLength).IsRequired();
        builder.Property(entry => entry.ReversesEntryId).HasColumnName("reverses_entry_id");

        builder.HasMany(entry => entry.Lines).WithOne().HasForeignKey(line => line.EntryId).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(entry => entry.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(entry => new { entry.Kind, entry.SourceId }).IsUnique().HasDatabaseName("ux_journal_entries_business_key");
        builder.HasIndex(entry => entry.SourceId).HasDatabaseName("ix_journal_entries_source_id");
        builder.HasIndex(entry => entry.EffectiveAt).HasDatabaseName("ix_journal_entries_effective_at");
        builder.HasOne<JournalEntry>().WithMany().HasForeignKey(entry => entry.ReversesEntryId).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>Table <c>journal_lines</c>, keyed by (entry, line number); every line names an account of the chart.</summary>
internal sealed class JournalLineConfiguration : IEntityTypeConfiguration<JournalLine>
{
    public void Configure(EntityTypeBuilder<JournalLine> builder)
    {
        builder.ToTable("journal_lines", table =>
        {
            table.HasCheckConstraint("ck_journal_lines_amount", "amount > 0");
            table.HasCheckConstraint("ck_journal_lines_side", "side IN ('Debit', 'Credit')");
        });
        builder.HasKey(line => new { line.EntryId, line.LineNumber });
        builder.Ignore(line => line.CreditMinusDebit);

        builder.Property(line => line.EntryId).HasColumnName("entry_id");
        builder.Property(line => line.LineNumber).HasColumnName("line_number");
        builder.Property(line => line.AccountCode).HasColumnName("account_code").HasMaxLength(32).IsRequired();
        builder.Property(line => line.Side).HasColumnName("side").HasConversion<string>().HasMaxLength(8);
        builder.Property(line => line.Amount).HasColumnName("amount");
        builder.Property(line => line.WalletId).HasColumnName("wallet_id");
        builder.Property(line => line.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
        builder.Property(line => line.EffectiveAt).HasColumnName("effective_at");
        builder.Property(line => line.SourceId).HasColumnName("source_id");

        builder.HasOne<Account>().WithMany().HasForeignKey(line => line.AccountCode).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(line => new { line.AccountCode, line.EffectiveAt }).HasDatabaseName("ix_journal_lines_account_effective_at");
        builder.HasIndex(line => new { line.WalletId, line.EffectiveAt }).HasDatabaseName("ix_journal_lines_wallet_effective_at");
        builder.HasIndex(line => new { line.AccountCode, line.SourceId }).HasDatabaseName("ix_journal_lines_account_source");
    }
}

/// <summary>Table <c>payout_outcomes</c>: one per withdrawal.</summary>
internal sealed class PayoutOutcomeConfiguration : IEntityTypeConfiguration<PayoutOutcome>
{
    public void Configure(EntityTypeBuilder<PayoutOutcome> builder)
    {
        builder.ToTable("payout_outcomes");
        builder.HasKey(outcome => outcome.Id);
        builder.Ignore(outcome => outcome.DomainEvents);
        builder.Ignore(outcome => outcome.WithdrawalId);
        builder.Property(outcome => outcome.Id).HasColumnName("withdrawal_id").ValueGeneratedNever();
        builder.Property(outcome => outcome.PayoutId).HasColumnName("payout_id");
        builder.Property(outcome => outcome.Succeeded).HasColumnName("succeeded");
        builder.Property(outcome => outcome.ReasonCode).HasColumnName("reason_code").HasMaxLength(PayoutOutcome.MaxReasonLength);
        builder.Property(outcome => outcome.EventId).HasColumnName("event_id");
        builder.Property(outcome => outcome.OccurredAt).HasColumnName("occurred_at");
        builder.Property(outcome => outcome.RecordedAt).HasColumnName("recorded_at");
    }
}

/// <summary>Table <c>wallet_balance_reports</c>: one per top-up.</summary>
internal sealed class WalletBalanceReportConfiguration : IEntityTypeConfiguration<WalletBalanceReport>
{
    public void Configure(EntityTypeBuilder<WalletBalanceReport> builder)
    {
        builder.ToTable("wallet_balance_reports");
        builder.HasKey(report => report.Id);
        builder.Ignore(report => report.DomainEvents);
        builder.Ignore(report => report.TopUpId);
        builder.Property(report => report.Id).HasColumnName("top_up_id").ValueGeneratedNever();
        builder.Property(report => report.WalletId).HasColumnName("wallet_id");
        builder.Property(report => report.Balance).HasColumnName("balance");
        builder.Property(report => report.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
        builder.Property(report => report.AsOf).HasColumnName("as_of");
        builder.HasIndex(report => new { report.WalletId, report.AsOf }).HasDatabaseName("ix_wallet_balance_reports_wallet_as_of");
    }
}
