using Partners.Domain.BankPayments;
using Partners.Domain.CardCharges;
using Partners.Domain.SeedWork;

namespace Partners.Domain.UnitTests;

public class CardChargeTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 9, 0, 0, DateTimeKind.Utc);

    private static Money Bdt(long minorUnits) => Money.Create(minorUnits, "BDT");

    [Fact]
    public void A_new_charge_is_approved_with_a_stable_reference()
    {
        var topUpId = Guid.NewGuid();

        var charge = CardCharge.Charge(topUpId, Guid.NewGuid(), Bdt(50_000), decline: false, Now);

        Assert.Equal(CardChargeOutcome.Approved, charge.Outcome);
        Assert.Equal($"fake-card-{topUpId:N}", charge.Reference);
        var approved = Assert.IsType<CardChargeApprovedDomainEvent>(Assert.Single(charge.DomainEvents));
        Assert.Equal((topUpId, 50_000L, "BDT", Now), (approved.TopUpId, approved.Amount, approved.Currency, approved.OccurredOn));
    }

    [Fact]
    public void A_declined_charge_keeps_its_reason()
    {
        var charge = CardCharge.Charge(Guid.NewGuid(), Guid.NewGuid(), Bdt(1), decline: true, Now);

        Assert.Equal((CardChargeOutcome.Declined, CardDeclineReasons.CardDeclined), (charge.Outcome, charge.ReasonCode));
        var declined = Assert.IsType<CardChargeDeclinedDomainEvent>(Assert.Single(charge.DomainEvents));
        Assert.True(declined.Stored);
    }

    [Fact]
    public void A_repeat_raises_the_stored_answer_again_with_its_original_time()
    {
        var charge = CardCharge.Charge(Guid.NewGuid(), Guid.NewGuid(), Bdt(700), decline: false, Now);
        charge.ClearDomainEvents();

        var repeat = charge.Repeat(Bdt(700), Now.AddMinutes(5));

        Assert.Equal(new CardRepeat(CardRepeatResult.Repeated, CardChargeOutcome.Approved, null), repeat);
        Assert.Equal(2, charge.Requests);
        var again = Assert.IsType<CardChargeApprovedDomainEvent>(Assert.Single(charge.DomainEvents));
        Assert.Equal(Now, again.OccurredOn);
    }

    [Fact]
    public void A_repeat_with_another_amount_is_a_mismatch_that_is_not_stored()
    {
        var charge = CardCharge.Charge(Guid.NewGuid(), Guid.NewGuid(), Bdt(700), decline: false, Now);
        charge.ClearDomainEvents();

        var repeat = charge.Repeat(Bdt(800), Now);

        Assert.Equal(
            new CardRepeat(CardRepeatResult.KeyMismatch, CardChargeOutcome.Declined, CardDeclineReasons.IdempotencyKeyMismatch), repeat);
        Assert.Equal(CardChargeOutcome.Approved, charge.Outcome);
        var declined = Assert.IsType<CardChargeDeclinedDomainEvent>(Assert.Single(charge.DomainEvents));
        Assert.Equal((CardDeclineReasons.IdempotencyKeyMismatch, false, 800L), (declined.ReasonCode, declined.Stored, declined.Amount));
    }

    [Fact]
    public void A_repeat_with_another_currency_is_a_mismatch_too()
    {
        var charge = CardCharge.Charge(Guid.NewGuid(), Guid.NewGuid(), Bdt(700), decline: false, Now);

        Assert.Equal(CardRepeatResult.KeyMismatch, charge.Repeat(Money.Create(700, "USD"), Now).Result);
    }

    [Fact]
    public void Every_request_moves_the_version_on()
    {
        var charge = CardCharge.Charge(Guid.NewGuid(), Guid.NewGuid(), Bdt(700), decline: false, Now);
        var created = charge.Version;

        charge.Repeat(Bdt(700), Now);
        charge.Repeat(Bdt(800), Now);

        Assert.Equal(created + 2, charge.Version);
    }

    [Fact]
    public void A_charge_needs_its_ids_and_an_amount()
    {
        Assert.Throws<DomainException>(() => CardCharge.Charge(Guid.Empty, Guid.NewGuid(), Bdt(1), decline: false, Now));
        Assert.Throws<DomainException>(() => CardCharge.Charge(Guid.NewGuid(), Guid.Empty, Bdt(1), decline: false, Now));
        Assert.Throws<DomainException>(() => CardCharge.Charge(Guid.NewGuid(), Guid.NewGuid(), null!, decline: false, Now));
    }
}

public class MoneyTests
{
    [Theory]
    [InlineData(0, "BDT")]
    [InlineData(-5, "BDT")]
    [InlineData(10, "bdt")]
    [InlineData(10, "TAKA")]
    [InlineData(10, null)]
    public void Bad_money_is_refused(long amount, string? currency) =>
        Assert.Throws<DomainException>(() => Money.Create(amount, currency));

    [Fact]
    public void Two_amounts_are_equal_when_amount_and_currency_are()
    {
        Assert.Equal(Money.Create(700, "BDT"), Money.Create(700, "BDT"));
        Assert.NotEqual(Money.Create(700, "BDT"), Money.Create(800, "BDT"));
        Assert.NotEqual(Money.Create(700, "BDT"), Money.Create(700, "USD"));
        Assert.Equal((700L, "BDT"), (Money.Create(700, "BDT").MinorUnits, Money.Create(700, "BDT").Currency));
    }

    [Fact]
    public void A_stored_amount_is_restored_as_it_was()
    {
        Assert.Equal(Money.Create(700, "BDT"), Money.Restore(700, "BDT"));
    }

    [Theory]
    [InlineData("BDT", true)]
    [InlineData("bdt", false)]
    [InlineData("BD", false)]
    [InlineData(null, false)]
    public void The_currency_rule_is_three_upper_case_letters(string? currency, bool expected) =>
        Assert.Equal(expected, Money.IsCurrencyCode(currency));
}

public class FakeCardRulesTests
{
    [Theory]
    [InlineData(0.0, 0.0, false)] // a rate of 0 approves every charge
    [InlineData(0.5, 0.1, true)]
    [InlineData(0.5, 0.5, false)]
    [InlineData(1.0, 0.99, true)]
    public void A_new_charge_is_declined_below_the_decline_rate(double declineRate, double sample, bool expected) =>
        Assert.Equal(expected, FakeCardRules.Declines(declineRate, sample));
}

public class BankPaymentTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Money Amount = Money.Create(25_000, "BDT");

    [Fact]
    public void An_accepted_call_is_stored_and_raised()
    {
        var payment = BankPayment.Open(Guid.NewGuid(), Amount, Now);

        Assert.Equal(new BankCall(BankCallResult.Decided, BankBehaviour.Accept), payment.Call(1, Amount, _ => BankBehaviour.Accept, Now));

        Assert.Equal((BankPaymentOutcome.Accepted, 1, 1), (payment.Outcome!.Value, payment.Calls, payment.AnsweredAttempt!.Value));
        Assert.Equal(BankPayment.ReferenceFor(payment.Id), payment.BankReference);
        Assert.IsType<BankPaymentAcceptedDomainEvent>(Assert.Single(payment.DomainEvents));
    }

    [Fact]
    public void A_lost_answer_pays_but_raises_nothing_and_the_next_call_gets_the_acceptance()
    {
        var payment = BankPayment.Open(Guid.NewGuid(), Amount, Now);

        Assert.Equal(BankBehaviour.LoseAnswer, payment.Call(1, Amount, _ => BankBehaviour.LoseAnswer, Now).Behaviour);
        Assert.Empty(payment.DomainEvents);
        Assert.Equal(BankPaymentOutcome.Accepted, payment.Outcome);

        Assert.Equal(
            new BankCall(BankCallResult.Repeated, null),
            payment.Call(2, Amount, _ => throw new InvalidOperationException("not asked"), Now.AddSeconds(30)));
        var accepted = Assert.IsType<BankPaymentAcceptedDomainEvent>(Assert.Single(payment.DomainEvents));
        Assert.Equal((1, Now), (accepted.Attempt, accepted.OccurredOn));
        Assert.Equal(2, payment.Calls);
    }

    [Fact]
    public void Unavailable_is_raised_for_its_attempt_and_not_remembered()
    {
        var payment = BankPayment.Open(Guid.NewGuid(), Amount, Now);

        Assert.Equal(BankCallResult.Decided, payment.Call(3, Amount, _ => BankBehaviour.Unavailable, Now).Result);

        Assert.Null(payment.Outcome);
        var unavailable = Assert.IsType<BankPaymentUnavailableDomainEvent>(Assert.Single(payment.DomainEvents));
        Assert.Equal((3, BankCodes.Unavailable), (unavailable.Attempt, unavailable.Code));
    }

    [Fact]
    public void A_known_key_with_another_amount_is_declined_without_being_stored()
    {
        var payment = BankPayment.Open(Guid.NewGuid(), Amount, Now);
        payment.Call(1, Amount, _ => BankBehaviour.Unavailable, Now);
        payment.ClearDomainEvents();

        Assert.Equal(new BankCall(BankCallResult.KeyReused, null), payment.Call(2, Money.Create(99, "BDT"), _ => BankBehaviour.Accept, Now));

        Assert.Null(payment.Outcome);
        var declined = Assert.IsType<BankPaymentDeclinedDomainEvent>(Assert.Single(payment.DomainEvents));
        Assert.Equal((BankCodes.IdempotencyKeyReused, false), (declined.Code, declined.Stored));
    }

    [Fact]
    public void A_decline_is_definitive_for_the_key()
    {
        var payment = BankPayment.Open(Guid.NewGuid(), Amount, Now);
        payment.Call(1, Amount, _ => BankBehaviour.Decline, Now);
        payment.ClearDomainEvents();

        Assert.Equal(BankCallResult.Repeated, payment.Call(2, Amount, _ => BankBehaviour.Accept, Now).Result);

        var declined = Assert.IsType<BankPaymentDeclinedDomainEvent>(Assert.Single(payment.DomainEvents));
        Assert.Equal((BankCodes.AccountClosed, true, 1), (declined.Code, declined.Stored, declined.Attempt));
    }

    [Fact]
    public void An_attempt_is_numbered_from_one()
    {
        var payment = BankPayment.Open(Guid.NewGuid(), Amount, Now);

        Assert.Throws<DomainException>(() => payment.Call(0, Amount, _ => BankBehaviour.Accept, Now));
    }

    [Fact]
    public void A_known_key_with_another_currency_is_reused_too()
    {
        var payment = BankPayment.Open(Guid.NewGuid(), Amount, Now);

        Assert.Equal(BankCallResult.KeyReused, payment.Call(1, Money.Create(25_000, "USD"), _ => BankBehaviour.Accept, Now).Result);
    }

    [Fact]
    public void Every_call_moves_the_version_on()
    {
        var payment = BankPayment.Open(Guid.NewGuid(), Amount, Now);

        payment.Call(1, Amount, _ => BankBehaviour.Unavailable, Now);
        payment.Call(2, Money.Create(99, "BDT"), _ => BankBehaviour.Accept, Now);
        payment.Call(3, Amount, _ => BankBehaviour.Accept, Now);
        payment.Call(4, Amount, _ => BankBehaviour.Accept, Now);

        Assert.Equal((4, 4), (payment.Calls, payment.Version));
    }

    [Fact]
    public void A_payment_needs_a_key_and_an_amount()
    {
        Assert.Throws<DomainException>(() => BankPayment.Open(Guid.Empty, Amount, Now));
        Assert.Throws<DomainException>(() => BankPayment.Open(Guid.NewGuid(), null!, Now));
    }

    [Fact]
    public void The_bank_reference_is_stable()
    {
        var key = Guid.Parse("0193c1a2-7f3e-7c41-9d0a-5b2e8f1c4a77");

        Assert.Equal("FB-0193C1A27F3E7C41", BankPayment.ReferenceFor(key));
    }
}

public class FakeBankRulesTests
{
    [Theory]
    [InlineData("FAIL-1", 1, BankBehaviour.Decline)]
    [InlineData("fail-2", 9, BankBehaviour.Decline)]
    [InlineData("FLAKY-1", 1, BankBehaviour.Unavailable)]
    [InlineData("FLAKY-1", 2, BankBehaviour.Unavailable)]
    [InlineData("flaky-1", 3, BankBehaviour.Accept)]
    [InlineData("OK-1", 1, BankBehaviour.Accept)]
    public void The_demo_prefixes_ignore_the_random_failures(string beneficiaryRef, int calls, BankBehaviour expected) =>
        Assert.Equal(expected, FakeBankRules.Decide(beneficiaryRef, calls, failureRate: 1, declineShare: 0, failureSample: 0, kindSample: 0.9));

    [Theory]
    [InlineData(0.5, 0.0, BankBehaviour.Accept)] // not a failure
    [InlineData(0.1, 0.1, BankBehaviour.Decline)] // a failure, in the decline share
    [InlineData(0.1, 0.3, BankBehaviour.LoseAnswer)] // transient, first half
    [InlineData(0.1, 0.9, BankBehaviour.Unavailable)] // transient, second half
    public void Other_references_fail_at_the_failure_rate(double failureSample, double kindSample, BankBehaviour expected) =>
        Assert.Equal(expected, FakeBankRules.Decide("acct-77", 1, failureRate: 0.2, declineShare: 0.2, failureSample, kindSample));
}
