using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Payout.Infrastructure.Bank;

/// <summary>
/// The fake bank's own record of one idempotency key (table <c>fake_bank.payments</c>): how often it was called and
/// the definitive answer it gave, if any. A real bank keeps this on its side; the fake one, which runs inside
/// Payout.Worker, keeps it in Payout's database, in a schema of its own, written outside Payout's transactions.
/// </summary>
/// <remarks>The beneficiary reference is not stored.</remarks>
public sealed class FakeBankPayment
{
    /// <summary>Required by EF Core.</summary>
    private FakeBankPayment()
    {
        Currency = string.Empty;
    }

    internal FakeBankPayment(Guid idempotencyKey, long amount, string currency, DateTime now)
    {
        IdempotencyKey = idempotencyKey;
        Amount = amount;
        Currency = currency;
        Calls = 1;
        FirstCallAt = now;
    }

    /// <summary>The caller's idempotency key (Payout's payout id).</summary>
    public Guid IdempotencyKey { get; private set; }

    /// <summary>The amount of the first call; a later call with the same key and another amount is refused.</summary>
    public long Amount { get; private set; }

    public string Currency { get; private set; }

    /// <summary>Calls received with this key, the first included.</summary>
    public int Calls { get; private set; }

    /// <summary><c>Accepted</c> or <c>Declined</c> once the bank has answered definitively; <see langword="null"/>
    /// before (only 503s so far, or no answer yet).</summary>
    public string? Outcome { get; private set; }

    /// <summary>The transfer's reference, when accepted.</summary>
    public string? BankReference { get; private set; }

    /// <summary>The decline code, when declined.</summary>
    public string? Code { get; private set; }

    public DateTime FirstCallAt { get; private set; }

    /// <summary>When the definitive answer was recorded.</summary>
    public DateTime? AnsweredAt { get; private set; }
}

internal sealed class FakeBankPaymentConfiguration : IEntityTypeConfiguration<FakeBankPayment>
{
    public const string Schema = "fake_bank";
    public const string TableName = "payments";

    public void Configure(EntityTypeBuilder<FakeBankPayment> builder)
    {
        builder.ToTable(TableName, Schema);
        builder.HasKey(payment => payment.IdempotencyKey);
        builder.Property(payment => payment.IdempotencyKey).HasColumnName("idempotency_key").ValueGeneratedNever();
        builder.Property(payment => payment.Amount).HasColumnName("amount");
        builder.Property(payment => payment.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
        builder.Property(payment => payment.Calls).HasColumnName("calls");
        builder.Property(payment => payment.Outcome).HasColumnName("outcome").HasMaxLength(16);
        builder.Property(payment => payment.BankReference).HasColumnName("bank_reference").HasMaxLength(64);
        builder.Property(payment => payment.Code).HasColumnName("code").HasMaxLength(64);
        builder.Property(payment => payment.FirstCallAt).HasColumnName("first_call_at");
        builder.Property(payment => payment.AnsweredAt).HasColumnName("answered_at");
    }
}
