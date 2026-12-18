using Partners.Domain.BankPayments;
using Partners.Domain.CardCharges;
using Partners.Domain.SeedWork;

namespace Partners.Domain.UnitTests;

public class CardChargeTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_new_charge_is_approved_with_a_stable_reference()
    {
        var topUpId = Guid.NewGuid();

        var charge = CardCharge.Charge(topUpId, Guid.NewGuid(), 50_000, "BDT", decline: false, Now);

        Assert.Equal(CardChargeOutcome.Approved, charge.Outcome);
        Assert.Equal($"fake-card-{topUpId:N}", charge.Reference);
        var approved = Assert.IsType<CardChargeApprovedDomainEvent>(Assert.Single(charge.DomainEvents));
        Assert.Equal((topUpId, 50_000L, "BDT", Now), (approved.TopUpId, approved.Amount, approved.Currency, approved.OccurredOn));
    }

    [Fact]
    public void A_declined_charge_keeps_its_reason()
    {
        var charge = CardCharge.Charge(Guid.NewGuid(), Guid.NewGuid(), 1, "BDT", decline: true, Now);

        Assert.Equal((CardChargeOutcome.Declined, CardDeclineReasons.CardDeclined), (charge.Outcome, charge.ReasonCode));
        var declined = Assert.IsType<CardChargeDeclinedDomainEvent>(Assert.Single(charge.DomainEvents));
        Assert.True(declined.Stored);
    }

    [Fact]
    public void A_repeat_raises_the_stored_answer_again_with_its_original_time()
    {
        var charge = CardCharge.Charge(Guid.NewGuid(), Guid.NewGuid(), 700, "BDT", decline: false, Now);
        charge.ClearDomainEvents();

        Assert.True(charge.Repeat(700, "BDT", Now.AddMinutes(5)));

        Assert.Equal(2, charge.Requests);
        var again = Assert.IsType<CardChargeApprovedDomainEvent>(Assert.Single(charge.DomainEvents));
        Assert.Equal(Now, again.OccurredOn);
    }

    [Fact]
    public void A_repeat_with_another_amount_is_a_mismatch_that_is_not_stored()
    {
        var charge = CardCharge.Charge(Guid.NewGuid(), Guid.NewGuid(), 700, "BDT", decline: false, Now);
        charge.ClearDomainEvents();

        Assert.False(charge.Repeat(800, "BDT", Now));

        Assert.Equal(CardChargeOutcome.Approved, charge.Outcome);
        var declined = Assert.IsType<CardChargeDeclinedDomainEvent>(Assert.Single(charge.DomainEvents));
        Assert.Equal((CardDeclineReasons.IdempotencyKeyMismatch, false, 800L), (declined.ReasonCode, declined.Stored, declined.Amount));
    }

    [Theory]
    [InlineData(0, "BDT")]
    [InlineData(-5, "BDT")]
    [InlineData(10, "bdt")]
    [InlineData(10, "TAKA")]
    public void Bad_money_is_refused(long amount, string currency) =>
        Assert.Throws<DomainException>(() => CardCharge.Charge(Guid.NewGuid(), Guid.NewGuid(), amount, currency, decline: false, Now));
}

public class BankPaymentTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void An_accepted_call_is_stored_and_raised()
    {
        var payment = BankPayment.Open(Guid.NewGuid(), 25_000, "BDT", Now);

        Assert.Equal(BankBehaviour.Accept, payment.Call(1, 25_000, "BDT", _ => BankBehaviour.Accept, Now));

        Assert.Equal((BankPaymentOutcome.Accepted, 1, 1), (payment.Outcome!.Value, payment.Calls, payment.AnsweredAttempt!.Value));
        Assert.Equal(BankPayment.ReferenceFor(payment.Id), payment.BankReference);
        Assert.IsType<BankPaymentAcceptedDomainEvent>(Assert.Single(payment.DomainEvents));
    }

    [Fact]
    public void A_lost_answer_pays_but_raises_nothing_and_the_next_call_gets_the_acceptance()
    {
        var payment = BankPayment.Open(Guid.NewGuid(), 25_000, "BDT", Now);

        Assert.Equal(BankBehaviour.LoseAnswer, payment.Call(1, 25_000, "BDT", _ => BankBehaviour.LoseAnswer, Now));
        Assert.Empty(payment.DomainEvents);
        Assert.Equal(BankPaymentOutcome.Accepted, payment.Outcome);

        Assert.Null(payment.Call(2, 25_000, "BDT", _ => throw new InvalidOperationException("not asked"), Now.AddSeconds(30)));
        var accepted = Assert.IsType<BankPaymentAcceptedDomainEvent>(Assert.Single(payment.DomainEvents));
        Assert.Equal((1, Now), (accepted.Attempt, accepted.OccurredOn));
        Assert.Equal(2, payment.Calls);
    }

    [Fact]
    public void Unavailable_is_raised_for_its_attempt_and_not_remembered()
    {
        var payment = BankPayment.Open(Guid.NewGuid(), 25_000, "BDT", Now);

        payment.Call(3, 25_000, "BDT", _ => BankBehaviour.Unavailable, Now);

        Assert.Null(payment.Outcome);
        var unavailable = Assert.IsType<BankPaymentUnavailableDomainEvent>(Assert.Single(payment.DomainEvents));
        Assert.Equal((3, BankCodes.Unavailable), (unavailable.Attempt, unavailable.Code));
    }

    [Fact]
    public void A_known_key_with_another_amount_is_declined_without_being_stored()
    {
        var payment = BankPayment.Open(Guid.NewGuid(), 25_000, "BDT", Now);
        payment.Call(1, 25_000, "BDT", _ => BankBehaviour.Unavailable, Now);
        payment.ClearDomainEvents();

        Assert.Null(payment.Call(2, 99, "BDT", _ => BankBehaviour.Accept, Now));

        Assert.Null(payment.Outcome);
        var declined = Assert.IsType<BankPaymentDeclinedDomainEvent>(Assert.Single(payment.DomainEvents));
        Assert.Equal((BankCodes.IdempotencyKeyReused, false), (declined.Code, declined.Stored));
    }

    [Fact]
    public void A_decline_is_definitive_for_the_key()
    {
        var payment = BankPayment.Open(Guid.NewGuid(), 25_000, "BDT", Now);
        payment.Call(1, 25_000, "BDT", _ => BankBehaviour.Decline, Now);
        payment.ClearDomainEvents();

        payment.Call(2, 25_000, "BDT", _ => BankBehaviour.Accept, Now);

        var declined = Assert.IsType<BankPaymentDeclinedDomainEvent>(Assert.Single(payment.DomainEvents));
        Assert.Equal((BankCodes.AccountClosed, true, 1), (declined.Code, declined.Stored, declined.Attempt));
    }

    [Fact]
    public void An_attempt_is_numbered_from_one()
    {
        var payment = BankPayment.Open(Guid.NewGuid(), 25_000, "BDT", Now);

        Assert.Throws<DomainException>(() => payment.Call(0, 25_000, "BDT", _ => BankBehaviour.Accept, Now));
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
