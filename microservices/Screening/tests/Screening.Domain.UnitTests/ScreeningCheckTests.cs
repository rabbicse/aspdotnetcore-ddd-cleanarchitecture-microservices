using Screening.Domain.ScreeningChecks;
using Screening.Domain.ScreeningChecks.Events;
using Screening.Domain.SeedWork;

namespace Screening.Domain.UnitTests;

public class ScreeningCheckTests
{
    private static readonly DateTime Requested = new(2026, 12, 16, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Now = new(2026, 12, 16, 9, 0, 1, DateTimeKind.Utc);

    private static ScreeningCheck Customer(string firstName, string lastName, Guid? customerId = null) =>
        ScreeningCheck.ScreenCustomer(
            Guid.CreateVersion7(), customerId ?? Guid.NewGuid(), ScreenedName.From(firstName, lastName),
            DemoSanctions.Candidates, Guid.NewGuid(), Requested, Now);

    // A flagged party is one whose latest customer check is flagged: Boris Blacklist and Olga Embargo are on the demo list.
    private static ScreeningCheck Transfer(long amount, bool senderFlagged = false, bool recipientFlagged = false, string currency = "BDT")
    {
        var sender = Guid.NewGuid();
        var recipient = Guid.NewGuid();
        return ScreeningCheck.ScreenTransfer(
            Guid.CreateVersion7(), Guid.NewGuid(), sender, recipient, Money.Create(amount, currency),
            senderFlagged ? Customer("Boris", "Blacklist", sender) : null,
            recipientFlagged ? Customer("Olga", "Embargo", recipient) : null,
            Guid.NewGuid(), Requested, Now);
    }

    [Fact]
    public void A_customer_whose_name_matches_nothing_is_cleared()
    {
        var customerId = Guid.NewGuid();

        var check = Customer("Rahim", "Uddin", customerId);

        Assert.Equal(ScreeningKind.Customer, check.Kind);
        Assert.Equal(ScreeningStatus.Cleared, check.Status);
        Assert.Null(check.ReasonCode);
        Assert.False(check.IsFlagged);
        Assert.Equal(customerId, check.CustomerId);
        Assert.Equal("rahim uddin", check.ScreenedName);
        Assert.Equal(Requested, check.RequestedOnUtc);
        Assert.Equal(Now, check.ScreenedOnUtc);

        var screened = Assert.IsType<CustomerScreenedDomainEvent>(Assert.Single(check.DomainEvents));
        Assert.Equal(check.Id, screened.ScreeningId);
        Assert.Equal(customerId, screened.CustomerId);
        Assert.Equal(ScreeningStatus.Cleared, screened.Status);
        Assert.Null(screened.ReasonCode);
        Assert.Equal(Now, screened.OccurredOn);
    }

    [Fact]
    public void A_customer_on_the_sanctions_list_is_flagged_with_a_reason_code_only()
    {
        var check = Customer("Ivan", "Sanctioned");

        Assert.Equal(ScreeningStatus.Flagged, check.Status);
        Assert.Equal(ReasonCodes.SanctionsMatch, check.ReasonCode);
        var screened = Assert.IsType<CustomerScreenedDomainEvent>(Assert.Single(check.DomainEvents));
        Assert.Equal(ReasonCodes.SanctionsMatch, screened.ReasonCode);
        Assert.DoesNotContain("ivan", screened.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_customer_check_needs_a_customer_and_a_source_event()
    {
        var name = ScreenedName.From("Rahim", "Uddin");

        Assert.Throws<DomainException>(() => ScreeningCheck.ScreenCustomer(
            Guid.NewGuid(), Guid.Empty, name, DemoSanctions.Candidates, Guid.NewGuid(), Requested, Now));
        Assert.Throws<DomainException>(() => ScreeningCheck.ScreenCustomer(
            Guid.NewGuid(), Guid.NewGuid(), name, DemoSanctions.Candidates, Guid.Empty, Requested, Now));
        Assert.Throws<DomainException>(() => ScreeningCheck.ScreenCustomer(
            Guid.Empty, Guid.NewGuid(), name, DemoSanctions.Candidates, Guid.NewGuid(), Requested, Now));
    }

    [Theory]
    [InlineData(1L)]
    [InlineData(TransferScreeningPolicy.SingleTransferLimit)]
    public void A_transfer_within_the_limit_between_clean_customers_is_cleared(long amount)
    {
        var check = Transfer(amount);

        Assert.Equal(ScreeningKind.Transfer, check.Kind);
        Assert.Equal(ScreeningStatus.Cleared, check.Status);
        Assert.Null(check.ReasonCode);
        Assert.Equal(amount, check.Amount);
        Assert.Equal("BDT", check.Currency);
        Assert.Null(check.ScreenedName);

        var screened = Assert.IsType<TransferScreenedDomainEvent>(Assert.Single(check.DomainEvents));
        Assert.Equal(check.TransferId, screened.TransferId);
        Assert.Equal(ScreeningStatus.Cleared, screened.Status);
    }

    [Fact]
    public void The_limit_is_50000_BDT_in_poisha()
    {
        Assert.Equal(5_000_000L, TransferScreeningPolicy.SingleTransferLimit);
    }

    [Fact]
    public void A_transfer_over_the_limit_is_flagged()
    {
        var check = Transfer(TransferScreeningPolicy.SingleTransferLimit + 1);

        Assert.Equal(ScreeningStatus.Flagged, check.Status);
        Assert.Equal(ReasonCodes.AmountOverLimit, check.ReasonCode);
    }

    [Fact]
    public void A_transfer_to_a_customer_flagged_at_onboarding_is_flagged()
    {
        var check = Transfer(100, recipientFlagged: true);

        Assert.Equal(ReasonCodes.RecipientFlagged, check.ReasonCode);
    }

    [Fact]
    public void A_transfer_from_a_customer_flagged_at_onboarding_is_flagged()
    {
        var check = Transfer(100, senderFlagged: true);

        Assert.Equal(ReasonCodes.SenderFlagged, check.ReasonCode);
    }

    [Theory]
    [InlineData(TransferScreeningPolicy.SingleTransferLimit + 1, true, true, ReasonCodes.AmountOverLimit)]
    [InlineData(100L, true, true, ReasonCodes.RecipientFlagged)]
    [InlineData(100L, true, false, ReasonCodes.SenderFlagged)]
    [InlineData(100L, false, false, null)]
    public void The_first_rule_broken_names_the_reason(long amount, bool senderFlagged, bool recipientFlagged, string? expected)
    {
        var sender = senderFlagged ? Customer("Boris", "Blacklist") : Customer("Rahim", "Uddin");
        var recipient = recipientFlagged ? Customer("Olga", "Embargo") : Customer("Karim", "Ahmed");

        Assert.Equal(expected, TransferScreeningPolicy.Evaluate(Money.Create(amount, "BDT"), sender, recipient));
    }

    [Fact]
    public void A_party_is_flagged_only_by_a_flagged_latest_customer_check()
    {
        var flagged = Customer("Olga", "Embargo");
        var erased = Customer("Olga", "Embargo");
        erased.ForgetName(Now.AddDays(31)); // retention keeps the outcome

        Assert.True(TransferScreeningPolicy.IsFlaggedParty(flagged));
        Assert.True(TransferScreeningPolicy.IsFlaggedParty(erased));
        Assert.False(TransferScreeningPolicy.IsFlaggedParty(Customer("Rahim", "Uddin")));
        Assert.False(TransferScreeningPolicy.IsFlaggedParty(null)); // never screened
        Assert.False(TransferScreeningPolicy.IsFlaggedParty(Transfer(TransferScreeningPolicy.SingleTransferLimit + 1)));
        Assert.Null(TransferScreeningPolicy.Evaluate(Money.Create(100, "BDT"), null, null));
    }

    [Fact]
    public void A_transfer_takes_only_the_parties_own_customer_checks()
    {
        var sender = Guid.NewGuid();
        var recipient = Guid.NewGuid();
        var someoneElses = Customer("Olga", "Embargo");

        Assert.Throws<ArgumentException>(() => ScreeningCheck.ScreenTransfer(
            Guid.NewGuid(), Guid.NewGuid(), sender, recipient, Money.Create(100, "BDT"), null, someoneElses, Guid.NewGuid(), Requested, Now));
        Assert.Throws<ArgumentException>(() => ScreeningCheck.ScreenTransfer(
            Guid.NewGuid(), Guid.NewGuid(), sender, recipient, Money.Create(100, "BDT"), Transfer(100), null, Guid.NewGuid(), Requested, Now));
    }

    [Fact]
    public void A_transfer_check_keeps_its_amount_as_money()
    {
        var check = Transfer(1_234);

        Assert.Equal(Money.Create(1_234, "BDT"), check.TransferAmount);
        Assert.Equal(1_234L, check.Amount);
        Assert.Equal(Money.Bdt, check.Currency);
        Assert.Null(Customer("Rahim", "Uddin").TransferAmount);
    }

    [Theory]
    [InlineData(0L, "BDT")]
    [InlineData(-5L, "BDT")]
    [InlineData(100L, "USD")]
    [InlineData(100L, "bdt")]
    public void A_transfer_with_a_bad_amount_or_currency_cannot_be_screened(long amount, string currency)
    {
        Assert.Throws<DomainException>(() => Transfer(amount, currency: currency));
    }

    [Fact]
    public void A_transfer_check_needs_its_ids()
    {
        Assert.Throws<DomainException>(() => ScreeningCheck.ScreenTransfer(
            Guid.NewGuid(), Guid.Empty, Guid.NewGuid(), Guid.NewGuid(), Money.Create(100, "BDT"), null, null, Guid.NewGuid(), Requested, Now));
        Assert.Throws<DomainException>(() => ScreeningCheck.ScreenTransfer(
            Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, Guid.NewGuid(), Money.Create(100, "BDT"), null, null, Guid.NewGuid(), Requested, Now));
        Assert.Throws<DomainException>(() => ScreeningCheck.ScreenTransfer(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, Money.Create(100, "BDT"), null, null, Guid.NewGuid(), Requested, Now));
    }

    [Fact]
    public void Times_without_a_kind_are_taken_as_UTC()
    {
        var unspecified = DateTime.SpecifyKind(Requested, DateTimeKind.Unspecified);

        var check = ScreeningCheck.ScreenTransfer(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Money.Create(100, "BDT"), null, null, Guid.NewGuid(), unspecified, Now);

        Assert.Equal(DateTimeKind.Utc, check.RequestedOnUtc.Kind);
        Assert.Equal(Requested, check.RequestedOnUtc);
    }

    [Fact]
    public void Forgetting_the_name_keeps_the_outcome()
    {
        var check = Customer("Ivan", "Sanctioned");
        var later = Now.AddDays(30);

        check.ForgetName(later);
        check.ForgetName(later.AddDays(1)); // a second time changes nothing

        Assert.Null(check.ScreenedName);
        Assert.Equal(later, check.NameErasedOnUtc);
        Assert.True(check.IsFlagged);
        Assert.Equal(ReasonCodes.SanctionsMatch, check.ReasonCode);
    }

    [Fact]
    public void Resending_a_transfer_result_raises_the_same_result_again_and_changes_nothing()
    {
        var check = Transfer(5_000_001);
        check.ClearDomainEvents();

        check.ResendResult();

        var resent = Assert.IsType<TransferScreenedDomainEvent>(Assert.Single(check.DomainEvents));
        Assert.Equal(check.Id, resent.ScreeningId);
        Assert.Equal(check.TransferId, resent.TransferId);
        Assert.Equal(ScreeningStatus.Flagged, resent.Status);
        Assert.Equal(ReasonCodes.AmountOverLimit, resent.ReasonCode);
        Assert.Equal(Now, resent.OccurredOn);
        Assert.Equal(ScreeningStatus.Flagged, check.Status);
        Assert.Equal(Now, check.ScreenedOnUtc);
    }

    [Fact]
    public void Resending_a_customer_result_raises_the_same_result_again()
    {
        var check = Customer("Ivan", "Sanctioned");
        check.ClearDomainEvents();

        check.ResendResult();

        var resent = Assert.IsType<CustomerScreenedDomainEvent>(Assert.Single(check.DomainEvents));
        Assert.Equal(check.Id, resent.ScreeningId);
        Assert.Equal(ScreeningStatus.Flagged, resent.Status);
        Assert.Equal(Now, resent.OccurredOn);
    }

    [Fact]
    public void The_details_version_is_kept_to_the_microsecond_as_PostgreSQL_stores_it()
    {
        var precise = Requested.AddTicks(1_234_567); // 0.1234567 s

        var check = ScreeningCheck.ScreenCustomer(
            Guid.CreateVersion7(), Guid.NewGuid(), ScreenedName.From("Rahim", "Uddin"), DemoSanctions.Candidates,
            Guid.NewGuid(), precise, Now);

        Assert.Equal(Requested.AddTicks(1_234_560), check.RequestedOnUtc);
        Assert.Equal(DateTimeKind.Utc, check.RequestedOnUtc.Kind);
        Assert.Equal(check.RequestedOnUtc, ScreeningCheck.DetailsVersion(precise));
        Assert.Equal(Requested, ScreeningCheck.DetailsVersion(DateTime.SpecifyKind(Requested, DateTimeKind.Unspecified)));
    }

    [Fact]
    public void A_customer_check_covers_its_own_version_and_older_ones_but_not_newer_ones()
    {
        var check = Customer("Rahim", "Uddin");

        Assert.True(check.CoversDetailsOf(Requested));
        Assert.True(check.CoversDetailsOf(Requested.AddTicks(5))); // the same microsecond
        Assert.True(check.CoversDetailsOf(Requested.AddMinutes(-1)));
        Assert.False(check.CoversDetailsOf(Requested.AddMicroseconds(1)));
        Assert.False(Transfer(100).CoversDetailsOf(Requested));
    }
}
