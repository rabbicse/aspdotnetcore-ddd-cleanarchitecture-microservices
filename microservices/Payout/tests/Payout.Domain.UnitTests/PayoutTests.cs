using Payout.Domain.Payouts;
using Payout.Domain.SeedWork;
using PayoutAggregate = Payout.Domain.Payouts.Payout;

namespace Payout.Domain.UnitTests;

public class PayoutTests
{
    private static readonly DateTime Now = new(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc);
    private static readonly PayoutRetryPolicy Policy = new(3, TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(1), jitter: 0);

    private static PayoutAggregate NewPayout(string beneficiaryRef = "OK-0001") =>
        PayoutAggregate.Request(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 50_000, "BDT", beneficiaryRef, Now);

    [Fact]
    public void A_requested_payout_is_pending_and_due_at_once()
    {
        var payout = NewPayout();

        Assert.Equal(PayoutStatus.Pending, payout.Status);
        Assert.Equal(0, payout.Attempts);
        Assert.Equal(Now, payout.NextAttemptAt);
        Assert.True(payout.IsDue(Now));
        var requested = Assert.IsType<PayoutRequestedDomainEvent>(Assert.Single(payout.DomainEvents));
        Assert.Equal(payout.WithdrawalId, requested.WithdrawalId);
        Assert.Equal(Now, requested.OccurredOn);
    }

    [Theory]
    [InlineData(0, "BDT", "OK-1")]
    [InlineData(-5, "BDT", "OK-1")]
    [InlineData(100, "bdt", "OK-1")]
    [InlineData(100, "TAKA", "OK-1")]
    [InlineData(100, "BDT", "")]
    [InlineData(100, "BDT", " ")]
    public void An_invalid_request_is_refused(long amount, string currency, string beneficiaryRef)
    {
        Assert.Throws<DomainException>(() =>
            PayoutAggregate.Request(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), amount, currency, beneficiaryRef, Now));
    }

    [Fact]
    public void An_overlong_beneficiary_reference_is_refused()
    {
        Assert.Throws<DomainException>(() => NewPayout(new string('x', PayoutAggregate.MaxBeneficiaryRefLength + 1)));
    }

    [Fact]
    public void A_successful_attempt_makes_the_payout_succeed()
    {
        var payout = NewPayout();
        payout.ClearDomainEvents();

        Assert.True(payout.BeginAttempt(Now, Policy));
        payout.Succeed("FB-123", Now.AddSeconds(1));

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

        payout.BeginAttempt(Now, Policy);
        payout.Decline("account-closed", Now);

        Assert.Equal(PayoutStatus.Failed, payout.Status);
        Assert.Equal(PayoutFailureReasons.BankDeclined, payout.FailureReason);
        Assert.Equal("account-closed", payout.LastError);
        Assert.Null(payout.NextAttemptAt);
        var failed = Assert.IsType<PayoutFailedDomainEvent>(Assert.Single(payout.DomainEvents));
        Assert.Equal(("bank-declined", 1), (failed.ReasonCode, failed.Attempts));
    }

    [Fact]
    public void A_transient_failure_schedules_the_next_attempt_with_backoff()
    {
        var payout = NewPayout();
        payout.ClearDomainEvents();

        payout.BeginAttempt(Now, Policy);
        payout.FailTransiently("timeout", Now, Policy, randomSample: 0);

        Assert.Equal(PayoutStatus.Pending, payout.Status);
        Assert.Equal("timeout", payout.LastError);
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
            Assert.True(payout.BeginAttempt(now, Policy));
            payout.FailTransiently("unavailable", now, Policy, randomSample: 0);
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
    public void An_attempt_cut_short_still_counts_but_leaves_the_outcome_unknown_so_the_payout_never_fails_on_it()
    {
        var payout = NewPayout();
        for (var attempt = 1; attempt <= Policy.MaxAttempts; attempt++)
        {
            Assert.True(payout.BeginAttempt(Now, Policy)); // each one "crashed" before the bank answered
            Assert.True(payout.OutcomeUnknown);
        }

        // The bank may have paid on any of them: ask again (same key) instead of failing and releasing the hold.
        Assert.True(payout.BeginAttempt(Now, Policy));
        Assert.Equal((PayoutStatus.Pending, Policy.MaxAttempts + 1), (payout.Status, payout.Attempts));

        // Its definitive answer decides: a 503 means nothing was paid, and the attempts are used up.
        payout.FailTransiently("unavailable", Now, Policy, 0);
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
            payout.BeginAttempt(now, Policy);
            payout.FailTransiently("unavailable", now, Policy, 0);
            now = payout.NextAttemptAt!.Value;
        }

        Assert.True(payout.BeginAttempt(now, Policy));
        payout.RecordUnknownOutcome("timeout", now, Policy, randomSample: 0);

        Assert.Equal((PayoutStatus.Pending, 3, "timeout", true),
            (payout.Status, payout.Attempts, payout.LastError, payout.OutcomeUnknown));
        Assert.Equal(now.AddSeconds(8), payout.NextAttemptAt); // the backoff goes on (capped at MaxDelay)
        Assert.DoesNotContain(payout.DomainEvents, e => e is PayoutFailedDomainEvent);

        // The resolving attempt learns the bank had paid.
        now = payout.NextAttemptAt!.Value;
        Assert.True(payout.BeginAttempt(now, Policy));
        payout.Succeed("FB-1", now);
        Assert.Equal((PayoutStatus.Succeeded, 4, false), (payout.Status, payout.Attempts, payout.OutcomeUnknown));
    }

    [Fact]
    public void A_definitive_answer_clears_the_unknown_outcome()
    {
        var payout = NewPayout();
        payout.BeginAttempt(Now, Policy);
        payout.RecordUnknownOutcome("error", Now, Policy, 0);
        Assert.True(payout.OutcomeUnknown);

        payout.BeginAttempt(payout.NextAttemptAt!.Value, Policy);
        payout.FailTransiently("unavailable", Now, Policy, 0);

        Assert.False(payout.OutcomeUnknown);
    }

    [Fact]
    public void A_final_payout_cannot_change()
    {
        var payout = NewPayout();
        payout.BeginAttempt(Now, Policy);
        payout.Succeed("FB-1", Now);

        Assert.Throws<DomainException>(() => payout.BeginAttempt(Now, Policy));
        Assert.Throws<DomainException>(() => payout.Decline("account-closed", Now));
        Assert.Throws<DomainException>(() => payout.FailTransiently("unavailable", Now, Policy, 0));
        Assert.Throws<DomainException>(() => payout.RecordUnknownOutcome("timeout", Now, Policy, 0));
        Assert.Throws<DomainException>(() => payout.Succeed("FB-2", Now));
        Assert.False(payout.IsDue(Now.AddDays(1)));
    }

    [Fact]
    public void An_outcome_needs_a_started_attempt()
    {
        var payout = NewPayout();

        Assert.Throws<DomainException>(() => payout.Succeed("FB-1", Now));
        Assert.Throws<DomainException>(() => payout.Decline("account-closed", Now));
    }
}
