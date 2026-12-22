using Payout.Domain.Payouts;
using Payout.Domain.SeedWork;
using PayoutAggregate = Payout.Domain.Payouts.Payout;

namespace Payout.Domain.UnitTests;

public class PayoutTests
{
    private static readonly DateTime Now = new(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc);
    private static readonly PayoutRetryPolicy Policy = new(3, TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(1), jitter: 0);
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(30);

    private static PayoutAggregate NewPayout(string beneficiaryRef = "OK-0001") =>
        PayoutAggregate.Request(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 50_000, "BDT", beneficiaryRef, Now);

    private static PayoutAdvance Advance(PayoutAggregate payout, DateTime now) =>
        payout.Advance(now, Policy, AnswerTimeout, randomSample: 0);

    private static BankAnswerOutcome Answer(
        PayoutAggregate payout, int attempt, BankOutcome outcome, string detail, DateTime now) =>
        payout.ApplyBankAnswer(attempt, outcome, detail, now, Policy, randomSample: 0);

    [Fact]
    public void A_requested_payout_is_pending_and_due_at_once()
    {
        var payout = NewPayout();

        Assert.Equal(PayoutStatus.Pending, payout.Status);
        Assert.Equal(0, payout.Attempts);
        Assert.Equal(Now, payout.NextAttemptAt);
        Assert.Equal(1, payout.Version);
        Assert.True(payout.IsDue(Now));
        var requested = Assert.IsType<PayoutRequestedDomainEvent>(Assert.Single(payout.DomainEvents));
        Assert.Equal(payout.WithdrawalId, requested.WithdrawalId);
        Assert.Equal(Now, requested.OccurredOn);
    }

    [Theory]
    [InlineData(0, "BDT", "OK-1", PayoutErrorCodes.InvalidAmount)]
    [InlineData(-5, "BDT", "OK-1", PayoutErrorCodes.InvalidAmount)]
    [InlineData(100, "bdt", "OK-1", PayoutErrorCodes.InvalidCurrency)]
    [InlineData(100, "TAKA", "OK-1", PayoutErrorCodes.InvalidCurrency)]
    [InlineData(100, "BDT\n", "OK-1", PayoutErrorCodes.InvalidCurrency)]
    [InlineData(100, "BDT", "", PayoutErrorCodes.InvalidBeneficiaryRef)]
    [InlineData(100, "BDT", " ", PayoutErrorCodes.InvalidBeneficiaryRef)]
    public void An_invalid_request_fails_at_once_so_the_withdrawal_can_be_compensated(
        long amount, string currency, string beneficiaryRef, string brokenRule)
    {
        var withdrawalId = Guid.NewGuid();

        var payout = PayoutAggregate.Request(Guid.NewGuid(), withdrawalId, Guid.NewGuid(), amount, currency, beneficiaryRef, Now);

        AssertRefused(payout, withdrawalId, brokenRule);
    }

    [Fact]
    public void A_request_without_a_wallet_fails_at_once()
    {
        var withdrawalId = Guid.NewGuid();

        var payout = PayoutAggregate.Request(Guid.NewGuid(), withdrawalId, Guid.Empty, 100, "BDT", "OK-1", Now);

        AssertRefused(payout, withdrawalId, PayoutErrorCodes.InvalidWalletId);
    }

    [Fact]
    public void A_request_with_missing_currency_and_beneficiary_fails_at_once_and_stores_no_null()
    {
        var withdrawalId = Guid.NewGuid();

        var payout = PayoutAggregate.Request(Guid.NewGuid(), withdrawalId, Guid.NewGuid(), 100, null!, null!, Now);

        AssertRefused(payout, withdrawalId, PayoutErrorCodes.InvalidCurrency);
        Assert.Equal((string.Empty, string.Empty), (payout.Currency, payout.BeneficiaryRef));
    }

    [Fact]
    public void An_overlong_beneficiary_reference_fails_the_request_and_is_not_stored()
    {
        var withdrawalId = Guid.NewGuid();
        var overlong = new string('x', PayoutAggregate.MaxBeneficiaryRefLength + 1);

        var payout = PayoutAggregate.Request(Guid.NewGuid(), withdrawalId, Guid.NewGuid(), 100, "BDT", overlong, Now);

        AssertRefused(payout, withdrawalId, PayoutErrorCodes.InvalidBeneficiaryRef);
        Assert.Equal(string.Empty, payout.BeneficiaryRef); // not cut to fit: dropped, and the rule named in LastError
        Assert.Equal("BDT", payout.Currency);
    }

    [Fact]
    public void A_request_nobody_could_be_told_about_is_refused()
    {
        Assert.Throws<DomainException>(() =>
            PayoutAggregate.Request(Guid.NewGuid(), Guid.Empty, Guid.NewGuid(), 100, "BDT", "OK-1", Now));
        Assert.Throws<DomainException>(() =>
            PayoutAggregate.Request(Guid.Empty, Guid.NewGuid(), Guid.NewGuid(), 100, "BDT", "OK-1", Now));
    }

    [Fact]
    public void A_refused_request_is_never_asked_of_the_bank_and_ignores_answers()
    {
        var payout = PayoutAggregate.Request(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 0, "BDT", "OK-1", Now);
        payout.ClearDomainEvents();
        var version = payout.Version;

        Assert.Equal(PayoutAdvance.NotDue, Advance(payout, Now.AddDays(1)));
        Assert.Equal(BankAnswerOutcome.Ignored, Answer(payout, 1, BankOutcome.Declined, "account-closed", Now));
        Assert.Equal(BankAnswerOutcome.Contradicting, Answer(payout, 1, BankOutcome.Accepted, "FB-1", Now));

        Assert.Empty(payout.DomainEvents);
        Assert.Equal((PayoutStatus.Failed, version), (payout.Status, payout.Version));
    }

    [Fact]
    public void An_accepted_answer_makes_the_payout_succeed()
    {
        var payout = NewPayout();
        payout.ClearDomainEvents();

        Assert.Equal(PayoutAdvance.Requested, Advance(payout, Now));
        payout.ClearDomainEvents();
        Assert.Equal(BankAnswerOutcome.Applied, Answer(payout, 1, BankOutcome.Accepted, "FB-123", Now.AddSeconds(1)));

        Assert.Equal(PayoutStatus.Succeeded, payout.Status);
        Assert.True(payout.IsFinal);
        Assert.Equal(1, payout.Attempts);
        Assert.Equal("FB-123", payout.BankReference);
        Assert.Null(payout.NextAttemptAt);
        Assert.Equal(Now.AddSeconds(1), payout.CompletedAt);
        var succeeded = Assert.IsType<PayoutSucceededDomainEvent>(Assert.Single(payout.DomainEvents));
        Assert.Equal((payout.Id, payout.WithdrawalId, 1, "FB-123"),
            (succeeded.PayoutId, succeeded.WithdrawalId, succeeded.Attempts, succeeded.BankReference));
    }

    [Fact]
    public void A_decline_fails_the_payout_at_once_without_retry()
    {
        var payout = NewPayout();
        payout.ClearDomainEvents();

        Advance(payout, Now);
        payout.ClearDomainEvents();
        Assert.Equal(BankAnswerOutcome.Applied, Answer(payout, 1, BankOutcome.Declined, "account-closed", Now));

        Assert.Equal(PayoutStatus.Failed, payout.Status);
        Assert.Equal(PayoutFailureReasons.BankDeclined, payout.FailureReason);
        Assert.Equal("account-closed", payout.LastError);
        Assert.Null(payout.NextAttemptAt);
        var failed = Assert.IsType<PayoutFailedDomainEvent>(Assert.Single(payout.DomainEvents));
        Assert.Equal(("bank-declined", 1), (failed.ReasonCode, failed.Attempts));
    }

    [Fact]
    public void A_503_schedules_the_next_attempt_with_backoff()
    {
        var payout = NewPayout();
        payout.ClearDomainEvents();

        Advance(payout, Now);
        payout.ClearDomainEvents();
        Assert.Equal(BankAnswerOutcome.Applied, Answer(payout, 1, BankOutcome.Unavailable, "unavailable", Now));

        Assert.Equal(PayoutStatus.Pending, payout.Status);
        Assert.Equal("unavailable", payout.LastError);
        Assert.Equal(Now.AddSeconds(2), payout.NextAttemptAt);
        Assert.False(payout.IsDue(Now.AddSeconds(1)));
        Assert.True(payout.IsDue(Now.AddSeconds(2)));
        var failed = Assert.IsType<PayoutAttemptFailedDomainEvent>(Assert.Single(payout.DomainEvents));
        Assert.Equal(Now.AddSeconds(2), failed.NextAttemptAt);
    }

    [Fact]
    public void The_retry_schedule_doubles_until_the_attempts_run_out()
    {
        var payout = NewPayout();
        var now = Now;
        var delays = new List<TimeSpan>();

        for (var attempt = 1; attempt <= Policy.MaxAttempts; attempt++)
        {
            Assert.True(payout.IsDue(now));
            Assert.Equal(PayoutAdvance.Requested, Advance(payout, now));
            Assert.Equal(BankAnswerOutcome.Applied, Answer(payout, attempt, BankOutcome.Unavailable, "unavailable", now));
            if (payout.NextAttemptAt is { } next)
            {
                delays.Add(next - now);
                now = next;
            }
        }

        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)], delays);
        Assert.Equal(PayoutStatus.Failed, payout.Status);
        Assert.Equal(PayoutFailureReasons.AttemptsExhausted, payout.FailureReason);
        Assert.Equal(3, payout.Attempts);
        var failed = Assert.IsType<PayoutFailedDomainEvent>(payout.DomainEvents.Last());
        Assert.Equal(("attempts-exhausted", 3), (failed.ReasonCode, failed.Attempts));
    }

    [Fact]
    public void Attempts_that_got_no_answer_still_count_but_the_payout_never_fails_on_them()
    {
        var payout = NewPayout();
        var now = Now;
        for (var attempt = 1; attempt <= Policy.MaxAttempts; attempt++)
        {
            Assert.Equal(PayoutAdvance.Requested, Advance(payout, now));
            Assert.True(payout.OutcomeUnknown);
            now = payout.AnswerDueAt!.Value;
            Assert.Equal(PayoutAdvance.TimedOut, Advance(payout, now)); // no answer in time
            now = payout.NextAttemptAt!.Value;
        }

        // The bank may have paid on any of them: ask again (same key) instead of failing and releasing the hold.
        Assert.Equal(PayoutAdvance.RequestedToResolve, Advance(payout, now));
        Assert.Equal((PayoutStatus.Pending, Policy.MaxAttempts + 1), (payout.Status, payout.Attempts));
        Assert.DoesNotContain(payout.DomainEvents, e => e is PayoutFailedDomainEvent);

        // Its definitive answer decides: a 503 means nothing was paid, and the attempts are used up.
        Assert.Equal(BankAnswerOutcome.Applied, Answer(payout, payout.Attempts, BankOutcome.Unavailable, "unavailable", now));
        Assert.Equal((PayoutStatus.Failed, PayoutFailureReasons.AttemptsExhausted, false),
            (payout.Status, payout.FailureReason, payout.OutcomeUnknown));
    }

    [Fact]
    public void A_timeout_on_the_last_attempt_keeps_the_payout_pending_and_asks_the_bank_again()
    {
        var payout = NewPayout();
        var now = Now;
        for (var attempt = 1; attempt < Policy.MaxAttempts; attempt++)
        {
            Advance(payout, now);
            Answer(payout, attempt, BankOutcome.Unavailable, "unavailable", now);
            now = payout.NextAttemptAt!.Value;
        }

        Assert.Equal(PayoutAdvance.Requested, Advance(payout, now));
        var deadline = payout.AnswerDueAt!.Value;
        Assert.Equal(PayoutAdvance.TimedOut, Advance(payout, deadline));

        Assert.Equal((PayoutStatus.Pending, 3, PayoutErrorCodes.Timeout, true),
            (payout.Status, payout.Attempts, payout.LastError, payout.OutcomeUnknown));
        Assert.Equal(deadline.AddSeconds(8), payout.NextAttemptAt); // the backoff goes on (capped at MaxDelay)
        Assert.DoesNotContain(payout.DomainEvents, e => e is PayoutFailedDomainEvent);

        // The resolving attempt learns the bank had paid.
        now = payout.NextAttemptAt!.Value;
        Assert.Equal(PayoutAdvance.RequestedToResolve, Advance(payout, now));
        Assert.Equal(BankAnswerOutcome.Applied, Answer(payout, 4, BankOutcome.Accepted, "FB-1", now));
        Assert.Equal((PayoutStatus.Succeeded, 4, false), (payout.Status, payout.Attempts, payout.OutcomeUnknown));
    }

    [Fact]
    public void Out_of_attempts_with_every_answer_definitive_the_next_round_fails_the_payout()
    {
        var payout = NewPayout();
        Advance(payout, Now);
        Answer(payout, 1, BankOutcome.Unavailable, "unavailable", Now);
        var lowered = new PayoutRetryPolicy(1, TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(1), jitter: 0);

        Assert.Equal(PayoutAdvance.Failed, payout.Advance(payout.NextAttemptAt!.Value, lowered, AnswerTimeout, 0));

        Assert.Equal((PayoutStatus.Failed, PayoutFailureReasons.AttemptsExhausted, 1),
            (payout.Status, payout.FailureReason, payout.Attempts));
    }

    [Fact]
    public void A_definitive_answer_clears_the_unknown_outcome()
    {
        var payout = NewPayout();
        Advance(payout, Now);
        Advance(payout, payout.AnswerDueAt!.Value);
        Assert.True(payout.OutcomeUnknown);

        Advance(payout, payout.NextAttemptAt!.Value);
        Answer(payout, 2, BankOutcome.Unavailable, "unavailable", Now);

        Assert.False(payout.OutcomeUnknown);
    }

    [Fact]
    public void A_succeeded_payout_ignores_a_repeated_answer_and_reports_a_contradicting_one()
    {
        var payout = NewPayout();
        Advance(payout, Now);
        Answer(payout, 1, BankOutcome.Accepted, "FB-1", Now);
        payout.ClearDomainEvents();
        var version = payout.Version;

        Assert.Equal(BankAnswerOutcome.Ignored, Answer(payout, 1, BankOutcome.Accepted, "FB-1", Now));
        Assert.Equal(BankAnswerOutcome.Ignored, Answer(payout, 2, BankOutcome.Accepted, "FB-1", Now)); // re-sent for a later attempt
        Assert.Equal(BankAnswerOutcome.Contradicting, Answer(payout, 1, BankOutcome.Accepted, "FB-2", Now));
        Assert.Equal(BankAnswerOutcome.Contradicting, Answer(payout, 1, BankOutcome.Declined, "account-closed", Now));
        Assert.Equal(BankAnswerOutcome.Stale, Answer(payout, 1, BankOutcome.Unavailable, "unavailable", Now));
        Assert.Equal(PayoutAdvance.NotDue, Advance(payout, Now.AddDays(1)));

        Assert.Empty(payout.DomainEvents);
        Assert.Equal((PayoutStatus.Succeeded, "FB-1", version), (payout.Status, payout.BankReference, payout.Version));
        Assert.False(payout.IsDue(Now.AddDays(1)));
    }

    [Fact]
    public void A_declined_payout_ignores_a_repeated_decline_and_reports_an_acceptance()
    {
        var payout = NewPayout();
        Advance(payout, Now);
        Answer(payout, 1, BankOutcome.Declined, "account-closed", Now);
        payout.ClearDomainEvents();

        Assert.Equal(BankAnswerOutcome.Ignored, Answer(payout, 1, BankOutcome.Declined, "account-closed", Now));
        Assert.Equal(BankAnswerOutcome.Stale, Answer(payout, 1, BankOutcome.Unavailable, "unavailable", Now));
        Assert.Equal(BankAnswerOutcome.Contradicting, Answer(payout, 1, BankOutcome.Accepted, "FB-1", Now));

        Assert.Empty(payout.DomainEvents);
        Assert.Equal((PayoutStatus.Failed, PayoutFailureReasons.BankDeclined, (string?)null),
            (payout.Status, payout.FailureReason, payout.BankReference));
    }

    [Fact]
    public void An_answer_before_any_attempt_is_stale()
    {
        var payout = NewPayout();
        payout.ClearDomainEvents();

        Assert.Equal(BankAnswerOutcome.Stale, Answer(payout, 1, BankOutcome.Accepted, "FB-1", Now));
        Assert.Equal(BankAnswerOutcome.Stale, Answer(payout, 1, BankOutcome.Declined, "account-closed", Now));

        Assert.Equal((PayoutStatus.Pending, 0), (payout.Status, payout.Attempts));
        Assert.Empty(payout.DomainEvents);
    }

    [Fact]
    public void An_acceptance_without_a_usable_bank_reference_is_refused()
    {
        var payout = NewPayout();
        Advance(payout, Now);

        Assert.Throws<DomainException>(() => Answer(payout, 1, BankOutcome.Accepted, " ", Now));
        Assert.Throws<DomainException>(() =>
            Answer(payout, 1, BankOutcome.Accepted, new string('R', PayoutAggregate.MaxCodeLength + 1), Now));

        Assert.Equal((PayoutStatus.Pending, true), (payout.Status, payout.IsAwaitingAnswer));
    }

    [Fact]
    public void An_attempt_asks_the_bank_with_the_payout_id_and_awaits_the_answer_until_the_deadline()
    {
        var payout = NewPayout();
        payout.ClearDomainEvents();

        Assert.Equal(PayoutAdvance.Requested, Advance(payout, Now));

        Assert.Equal((1, true, true), (payout.Attempts, payout.OutcomeUnknown, payout.IsAwaitingAnswer));
        Assert.Equal(Now + AnswerTimeout, payout.AnswerDueAt);
        Assert.Equal(payout.AnswerDueAt, payout.NextAttemptAt); // due again at the deadline, to notice no answer
        Assert.False(payout.IsDue(Now.AddSeconds(29)));
        var requested = Assert.IsType<PayoutBankPaymentRequestedDomainEvent>(Assert.Single(payout.DomainEvents));
        Assert.Equal((payout.Id, payout.WithdrawalId, 1, 50_000L, "BDT", "OK-0001", Now),
            (requested.PayoutId, requested.WithdrawalId, requested.Attempt, requested.Amount, requested.Currency,
                requested.BeneficiaryRef, requested.OccurredOn));

        // One request out at a time: before the deadline nothing happens.
        Assert.Equal(PayoutAdvance.NotDue, Advance(payout, Now.AddSeconds(29)));
        Assert.Single(payout.DomainEvents);
    }

    [Fact]
    public void No_answer_by_the_deadline_is_an_unknown_outcome_retried_after_the_backoff()
    {
        var payout = NewPayout();
        Advance(payout, Now);
        var deadline = payout.AnswerDueAt!.Value;
        payout.ClearDomainEvents();

        Assert.Equal(PayoutAdvance.TimedOut, Advance(payout, deadline));

        Assert.Equal((PayoutStatus.Pending, true, false, PayoutErrorCodes.Timeout),
            (payout.Status, payout.OutcomeUnknown, payout.IsAwaitingAnswer, payout.LastError));
        Assert.Equal(deadline.AddSeconds(2), payout.NextAttemptAt);
        var failed = Assert.IsType<PayoutAttemptFailedDomainEvent>(Assert.Single(payout.DomainEvents));
        Assert.Equal((1, PayoutErrorCodes.Timeout), (failed.Attempts, failed.ErrorCode));

        Assert.Equal(PayoutAdvance.Requested, Advance(payout, deadline.AddSeconds(2)));
        var again = payout.DomainEvents.OfType<PayoutBankPaymentRequestedDomainEvent>().Last();
        Assert.Equal((payout.Id, 2), (again.PayoutId, again.Attempt)); // same key, next attempt
    }

    [Fact]
    public void A_503_counts_only_for_the_latest_attempt_whose_outcome_is_unknown()
    {
        var payout = NewPayout();
        Advance(payout, Now);
        Advance(payout, Now.AddSeconds(30)); // timed out
        Advance(payout, Now.AddSeconds(32)); // attempt 2 out

        Assert.Equal(BankAnswerOutcome.Stale, Answer(payout, 1, BankOutcome.Unavailable, "unavailable", Now.AddSeconds(33)));
        Assert.True(payout.IsAwaitingAnswer);

        Assert.Equal(BankAnswerOutcome.Applied, Answer(payout, 2, BankOutcome.Unavailable, "unavailable", Now.AddSeconds(33)));
        Assert.Equal((PayoutStatus.Pending, false, false, "unavailable"),
            (payout.Status, payout.OutcomeUnknown, payout.IsAwaitingAnswer, payout.LastError));
        Assert.Equal(Now.AddSeconds(37), payout.NextAttemptAt); // 4 s after the second failed attempt

        // A repeat: that attempt has its answer already.
        Assert.Equal(BankAnswerOutcome.Stale, Answer(payout, 2, BankOutcome.Unavailable, "unavailable", Now.AddSeconds(34)));
        Assert.Equal(Now.AddSeconds(37), payout.NextAttemptAt);
    }

    [Fact]
    public void A_definitive_answer_after_the_deadline_still_finishes_the_payout()
    {
        var payout = NewPayout();
        Advance(payout, Now);
        Advance(payout, Now.AddSeconds(30)); // timed out

        Assert.Equal(BankAnswerOutcome.Applied, Answer(payout, 1, BankOutcome.Accepted, "FB-late", Now.AddSeconds(31)));

        Assert.Equal((PayoutStatus.Succeeded, false, (DateTime?)null), (payout.Status, payout.IsAwaitingAnswer, payout.NextAttemptAt));
    }

    [Fact]
    public void Every_change_bumps_the_version_and_a_no_op_does_not()
    {
        var payout = NewPayout();
        Assert.Equal(1, payout.Version);

        Advance(payout, Now);
        Assert.Equal(2, payout.Version);

        Assert.Equal(PayoutAdvance.NotDue, Advance(payout, Now.AddSeconds(1)));
        Assert.Equal(BankAnswerOutcome.Stale, Answer(payout, 7, BankOutcome.Unavailable, "unavailable", Now));
        Assert.Equal(2, payout.Version);

        Answer(payout, 1, BankOutcome.Unavailable, "unavailable", Now);
        Assert.Equal(3, payout.Version);

        Advance(payout, payout.NextAttemptAt!.Value);
        Answer(payout, 2, BankOutcome.Accepted, "FB-1", Now);
        Assert.Equal(5, payout.Version);

        Answer(payout, 2, BankOutcome.Accepted, "FB-1", Now); // repeated
        Assert.Equal(5, payout.Version);
    }

    private static void AssertRefused(PayoutAggregate payout, Guid withdrawalId, string brokenRule)
    {
        Assert.Equal((PayoutStatus.Failed, PayoutFailureReasons.InvalidRequest, brokenRule, 0),
            (payout.Status, payout.FailureReason, payout.LastError, payout.Attempts));
        Assert.Null(payout.NextAttemptAt);
        Assert.Equal(Now, payout.CompletedAt);
        Assert.False(payout.IsDue(Now.AddDays(1)));
        Assert.Collection(
            payout.DomainEvents,
            e => Assert.IsType<PayoutRequestedDomainEvent>(e),
            e =>
            {
                var failed = Assert.IsType<PayoutFailedDomainEvent>(e);
                Assert.Equal((payout.Id, withdrawalId, 0, "invalid-request", Now),
                    (failed.PayoutId, failed.WithdrawalId, failed.Attempts, failed.ReasonCode, failed.OccurredOn));
            });
        Assert.DoesNotContain(payout.DomainEvents, e => e is PayoutBankPaymentRequestedDomainEvent);
    }
}
