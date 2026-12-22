using Microsoft.EntityFrameworkCore;
using Partners.Application.IntegrationEvents;
using Partners.Application.IntegrationEvents.Consumed;
using Partners.Application.UseCases.BankPayments;
using Partners.Domain.BankPayments;

namespace Partners.Infrastructure.UnitTests;

/// <summary>The fake bank end to end: handler, unit of work, outbox (with the re-arm), SQLite.</summary>
public class FakeBankTests
{
    private static PayToBankCommand Attempt(Guid payoutId, int attempt, string beneficiaryRef, long amount = 25_000) =>
        new(payoutId, attempt, amount, "BDT", beneficiaryRef);

    [Fact]
    public async Task OK_is_accepted_and_answered_under_a_stable_event_id()
    {
        await using var harness = new PartnersHarness();
        var payoutId = Guid.NewGuid();

        var result = await harness.SendAsync(Attempt(payoutId, 1, "OK-1"));

        Assert.Equal(BankCallResult.Decided, result.Result);
        Assert.Equal(BankBehaviour.Accept, result.Behaviour);
        var message = Assert.Single(await harness.OutboxAsync());
        Assert.Equal((PartnersTopics.BankPaymentResults, payoutId.ToString(), Names.BankPaymentAccepted),
            (message.Topic, message.Key, message.EventName));
        Assert.Equal(StableEventId.For(Names.BankPaymentAccepted, payoutId), message.Id);
        Assert.Contains(BankPayment.ReferenceFor(payoutId), message.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FAIL_is_declined_for_good_and_a_retry_gets_the_same_decline()
    {
        await using var harness = new PartnersHarness();
        var payoutId = Guid.NewGuid();
        await harness.SendAsync(Attempt(payoutId, 1, "FAIL-1"));
        await harness.PublishAllAsync();

        await harness.SendAsync(Attempt(payoutId, 2, "FAIL-1"));

        var message = Assert.Single(await harness.OutboxAsync());
        Assert.Equal((Names.BankPaymentDeclined, StableEventId.For(Names.BankPaymentDeclined, payoutId)), (message.EventName, message.Id));
        Assert.Null(message.PublishedOnUtc); // re-armed
        Assert.Contains(BankCodes.AccountClosed, message.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FLAKY_is_unavailable_twice_then_accepted()
    {
        await using var harness = new PartnersHarness();
        var payoutId = Guid.NewGuid();

        var outcomes = new List<BankBehaviour?>();
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            outcomes.Add((await harness.SendAsync(Attempt(payoutId, attempt, "FLAKY-1"))).Behaviour);
        }

        Assert.Equal([BankBehaviour.Unavailable, BankBehaviour.Unavailable, BankBehaviour.Accept], outcomes);
        var messages = await harness.OutboxAsync();
        Assert.Equal(3, messages.Count);
        Assert.Contains(messages, m => m.Id == StableEventId.For(Names.BankPaymentUnavailable, PartnersIntegrationEventMapper.AttemptSubject(payoutId, 1)));
        Assert.Contains(messages, m => m.Id == StableEventId.For(Names.BankPaymentUnavailable, PartnersIntegrationEventMapper.AttemptSubject(payoutId, 2)));
        Assert.Contains(messages, m => m.EventName == Names.BankPaymentAccepted);
        var payment = await harness.QueryAsync(db => db.BankPayments.AsNoTracking().SingleAsync(p => p.Id == payoutId));
        Assert.Equal((3, BankPaymentOutcome.Accepted, 3), (payment.Calls, payment.Outcome!.Value, payment.AnsweredAttempt!.Value));
    }

    [Fact]
    public async Task A_lost_answer_pays_and_sends_nothing_and_the_next_attempt_learns_of_the_payment()
    {
        await using var harness = new PartnersHarness(bankFailureRate: 0.2, bankDeclineShare: 0.2);
        harness.BankRandom.Enqueue(0.1, 0.3); // a failure, transient, first half: the answer is lost
        var payoutId = Guid.NewGuid();

        var lost = await harness.SendAsync(Attempt(payoutId, 1, "acct-1"));

        Assert.Equal(BankBehaviour.LoseAnswer, lost.Behaviour);
        Assert.Empty(await harness.OutboxAsync());
        var paid = await harness.QueryAsync(db => db.BankPayments.AsNoTracking().SingleAsync(p => p.Id == payoutId));
        Assert.Equal(BankPaymentOutcome.Accepted, paid.Outcome);

        var retry = await harness.SendAsync(Attempt(payoutId, 2, "acct-1"));

        Assert.Equal(BankCallResult.Repeated, retry.Result);
        Assert.Null(retry.Behaviour); // the stored answer, not a new decision
        var message = Assert.Single(await harness.OutboxAsync());
        Assert.Equal(Names.BankPaymentAccepted, message.EventName);
        Assert.Contains("\"attempt\":1", message.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_known_key_with_another_amount_is_declined_as_reused_and_not_stored()
    {
        await using var harness = new PartnersHarness();
        var payoutId = Guid.NewGuid();
        await harness.SendAsync(Attempt(payoutId, 1, "FLAKY-1")); // unavailable: no answer kept

        var result = await harness.SendAsync(Attempt(payoutId, 2, "FLAKY-1", amount: 99));

        Assert.Equal(BankCallResult.KeyReused, result.Result);

        var reused = Assert.Single(await harness.OutboxAsync(), m => m.EventName == Names.BankPaymentDeclined);
        Assert.Contains(BankCodes.IdempotencyKeyReused, reused.Payload, StringComparison.Ordinal);
        var payment = await harness.QueryAsync(db => db.BankPayments.AsNoTracking().SingleAsync(p => p.Id == payoutId));
        Assert.Null(payment.Outcome);
        Assert.Equal(25_000, payment.Amount.MinorUnits);
    }

    [Fact]
    public async Task A_request_through_the_inbox_is_handled_once_and_the_beneficiary_is_not_stored()
    {
        await using var harness = new PartnersHarness();
        var requested = new BankPaymentRequestedIntegrationEvent(Guid.NewGuid(), 1, 10_000, "BDT", "OK-secret-destination");

        await harness.DispatchAsync(PartnersTopics.BankPaymentRequests, "payout.bank-payment-requested.v1", requested);
        await harness.DispatchAsync(PartnersTopics.BankPaymentRequests, "payout.bank-payment-requested.v1", requested);

        var payment = await harness.QueryAsync(db => db.BankPayments.AsNoTracking().SingleAsync(p => p.Id == requested.PayoutId));
        Assert.Equal(1, payment.Calls);
        var message = Assert.Single(await harness.OutboxAsync());
        Assert.DoesNotContain("secret-destination", message.Payload, StringComparison.Ordinal);
    }
}
