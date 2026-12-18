using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Partners.Domain.BankPayments;
using Partners.Domain.CardCharges;

namespace Partners.Infrastructure.Persistence.Configurations;

/// <summary>
/// <c>fake_card.charges</c>: the fake card gateway's memory, one row per top-up id (its idempotency key). Ids come from
/// Wallet, never from the database.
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
        builder.Property(charge => charge.Amount).HasColumnName("amount");
        builder.Property(charge => charge.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
        builder.Property(charge => charge.Outcome).HasColumnName("outcome").HasConversion<string>().HasMaxLength(16);
        builder.Property(charge => charge.Reference).HasColumnName("reference").HasMaxLength(CardCharge.MaxCodeLength);
        builder.Property(charge => charge.ReasonCode).HasColumnName("reason_code").HasMaxLength(CardCharge.MaxCodeLength);
        builder.Property(charge => charge.Requests).HasColumnName("requests");
        builder.Property(charge => charge.FirstRequestedAt).HasColumnName("first_requested_at");
        builder.Property(charge => charge.AnsweredAt).HasColumnName("answered_at");
    }
}

/// <summary>
/// <c>fake_bank.payments</c>: the fake bank's memory, one row per idempotency key (Payout's payout id): call count and
/// the first definitive answer. No beneficiary reference.
/// </summary>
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
        builder.Property(payment => payment.Amount).HasColumnName("amount");
        builder.Property(payment => payment.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
        builder.Property(payment => payment.Calls).HasColumnName("calls");
        builder.Property(payment => payment.Outcome).HasColumnName("outcome").HasConversion<string>().HasMaxLength(16);
        builder.Property(payment => payment.BankReference).HasColumnName("bank_reference").HasMaxLength(BankPayment.MaxCodeLength);
        builder.Property(payment => payment.Code).HasColumnName("code").HasMaxLength(BankPayment.MaxCodeLength);
        builder.Property(payment => payment.AnsweredAttempt).HasColumnName("answered_attempt");
        builder.Property(payment => payment.FirstCallAt).HasColumnName("first_call_at");
        builder.Property(payment => payment.AnsweredAt).HasColumnName("answered_at");
    }
}
