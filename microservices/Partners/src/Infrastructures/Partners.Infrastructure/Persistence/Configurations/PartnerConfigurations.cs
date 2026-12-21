using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Partners.Domain.BankPayments;
using Partners.Domain.CardCharges;
using Partners.Domain.SeedWork;

namespace Partners.Infrastructure.Persistence.Configurations;

/// <summary>
/// <c>fake_card.charges</c>: the fake card gateway's memory, one row per top-up id (its idempotency key). Ids come from
/// Wallet, never from the database. The amount is the <see cref="Money"/> value object, mapped as a complex property onto
/// the <c>amount</c> and <c>currency</c> columns; <c>version</c> is the optimistic-concurrency token.
/// </summary>
internal sealed class CardChargeConfiguration : IEntityTypeConfiguration<CardCharge>
{
    public const string Schema = "fake_card";
    public const string TableName = "charges";

    public void Configure(EntityTypeBuilder<CardCharge> builder)
    {
        builder.ToTable(TableName, Schema);
        builder.HasKey(charge => charge.Id);
        builder.Ignore(charge => charge.DomainEvents);
        builder.Ignore(charge => charge.TopUpId);

        builder.Property(charge => charge.Id).HasColumnName("top_up_id").ValueGeneratedNever();
        builder.Property(charge => charge.WalletId).HasColumnName("wallet_id");
        builder.ComplexProperty(charge => charge.Amount, amount =>
        {
            amount.Property(money => money.MinorUnits).HasColumnName("amount");
            amount.Property(money => money.Currency).HasColumnName("currency").HasMaxLength(Money.CurrencyLength).IsRequired();
        });
        builder.Property(charge => charge.Outcome).HasColumnName("outcome").HasConversion<string>().HasMaxLength(16);
        builder.Property(charge => charge.Reference).HasColumnName("reference").HasMaxLength(CardCharge.MaxCodeLength);
        builder.Property(charge => charge.ReasonCode).HasColumnName("reason_code").HasMaxLength(CardCharge.MaxCodeLength);
        builder.Property(charge => charge.Requests).HasColumnName("requests");
        builder.Property(charge => charge.FirstRequestedAt).HasColumnName("first_requested_at");
        builder.Property(charge => charge.AnsweredAt).HasColumnName("answered_at");
        builder.Property(charge => charge.Version).HasColumnName("version").IsConcurrencyToken();
    }
}

/// <summary>
/// <c>fake_bank.payments</c>: the fake bank's memory, one row per idempotency key (Payout's payout id): call count and
/// the first definitive answer. No beneficiary reference. The amount is mapped like the card charge's; <c>version</c> is
/// the optimistic-concurrency token (every call is a read-modify-write of the call count).
/// </summary>
/// <remarks>
/// A <c>version</c> column the aggregates bump, not PostgreSQL's <c>xmin</c>: the same token then works on SQLite (the
/// test harness and the worker factory) and is visible to the domain's tests.
/// </remarks>
internal sealed class BankPaymentConfiguration : IEntityTypeConfiguration<BankPayment>
{
    public const string Schema = "fake_bank";
    public const string TableName = "payments";

    public void Configure(EntityTypeBuilder<BankPayment> builder)
    {
        builder.ToTable(TableName, Schema);
        builder.HasKey(payment => payment.Id);
        builder.Ignore(payment => payment.DomainEvents);
        builder.Ignore(payment => payment.IdempotencyKey);

        builder.Property(payment => payment.Id).HasColumnName("idempotency_key").ValueGeneratedNever();
        builder.ComplexProperty(payment => payment.Amount, amount =>
        {
            amount.Property(money => money.MinorUnits).HasColumnName("amount");
            amount.Property(money => money.Currency).HasColumnName("currency").HasMaxLength(Money.CurrencyLength).IsRequired();
        });
        builder.Property(payment => payment.Calls).HasColumnName("calls");
        builder.Property(payment => payment.Outcome).HasColumnName("outcome").HasConversion<string>().HasMaxLength(16);
        builder.Property(payment => payment.BankReference).HasColumnName("bank_reference").HasMaxLength(BankPayment.MaxCodeLength);
        builder.Property(payment => payment.Code).HasColumnName("code").HasMaxLength(BankPayment.MaxCodeLength);
        builder.Property(payment => payment.AnsweredAttempt).HasColumnName("answered_attempt");
        builder.Property(payment => payment.FirstCallAt).HasColumnName("first_call_at");
        builder.Property(payment => payment.AnsweredAt).HasColumnName("answered_at");
        builder.Property(payment => payment.Version).HasColumnName("version").IsConcurrencyToken();
    }
}
