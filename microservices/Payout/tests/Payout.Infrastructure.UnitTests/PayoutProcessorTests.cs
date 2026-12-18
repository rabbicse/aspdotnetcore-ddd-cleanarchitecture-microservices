using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Payout.Application.Abstractions.Bank;
using Payout.Application.IntegrationEvents;
using Payout.Application.UseCases.Payouts.Answers;
using Payout.Application.UseCases.Payouts.Processing;
using Payout.Domain.Payouts;

namespace Payout.Infrastructure.UnitTests;

/// <summary>
/// The processor and the bank's answers end to end on SQLite: claim, the attempt's request staged in the outbox, the
/// answer recorded from <c>partners.bank-payment-results</c>, the outcome in the outbox; with a fake clock.
/// </summary>
public class PayoutProcessorTests
{
    [Fact]
    public async Task An_attempt_stages_a_bank_request_keyed_by_the_payout_id_through_the_outbox()
    {
        await using var harness = new ProcessorHarness();
        var requested = await harness.RequestAsync();

        Assert.Equal(PayoutAttemptOutcome.Requested, await harness.RoundAsync());

        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Pending, 1, true), (payout.Status, payout.Attempts, payout.OutcomeUnknown));
        Assert.Equal(ProcessorHarness.Start.UtcDateTime.AddSeconds(5), payout.AnswerDueAt);

        var message = Assert.Single(await harness.OutboxAsync());
        Assert.Equal((PayoutTopics.BankPaymentRequests, requested.PayoutId.ToString(), "payout.bank-payment-requested.v1"),
            (message.Topic, message.Key, message.EventName));
        Assert.Equal(StableEventId.For("payout.bank-payment-requested.v1", $"{requested.PayoutId:D}:1"), message.Id);
        using var payload = JsonDocument.Parse(message.Payload);
        Assert.Equal(requested.PayoutId, payload.RootElement.GetProperty("payoutId").GetGuid());
        Assert.Equal(1, payload.RootElement.GetProperty("attempt").GetInt32());
        Assert.Equal(25_000, payload.RootElement.GetProperty("amount").GetInt64());
        Assert.Equal("BDT", payload.RootElement.GetProperty("currency").GetString());
        Assert.Equal("OK-0001", payload.RootElement.GetProperty("beneficiaryRef").GetString());

        // While the answer is awaited the payout is not due.
        harness.Clock.Advance(TimeSpan.FromSeconds(4));
        Assert.Empty(await harness.Processor().ProcessDueAsync(CancellationToken.None));
    }

    [Fact]
    public async Task An_accepted_answer_succeeds_the_payout_and_publishes_payout_succeeded()
    {
        await using var harness = new ProcessorHarness();
        var withdrawalId = Guid.NewGuid();
        var requested = await harness.RequestAsync(withdrawalId: withdrawalId);
        await harness.RoundAsync();

        Assert.Equal(BankAnswerResult.Applied, await harness.AnswerAsync(requested.PayoutId, 1, BankOutcome.Accepted, "FB-OK-1"));

        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Succeeded, 1, "FB-OK-1", (DateTime?)null),
            (payout.Status, payout.Attempts, payout.BankReference, payout.AnswerDueAt));

        var message = Assert.Single(await harness.ResultsAsync());
        Assert.Equal((withdrawalId.ToString(), "payout.succeeded.v1"), (message.Key, message.EventName));
        Assert.Equal(StableEventId.For("payout.succeeded.v1", requested.PayoutId), message.Id);
        using var payload = JsonDocument.Parse(message.Payload);
        Assert.Equal(1, payload.RootElement.GetProperty("attempts").GetInt32());
        Assert.Equal("FB-OK-1", payload.RootElement.GetProperty("bankReference").GetString());
        Assert.DoesNotContain("OK-0001", message.Payload, StringComparison.Ordinal); // no beneficiary in the result

        // Final: never asked again.
        harness.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Empty(await harness.Processor().ProcessDueAsync(CancellationToken.None));
        Assert.Single(await harness.BankRequestsAsync());
    }

    [Fact]
    public async Task A_decline_fails_the_payout_at_once_and_is_never_retried()
    {
        await using var harness = new ProcessorHarness();
        var requested = await harness.RequestAsync();
        await harness.RoundAsync();

        await harness.AnswerAsync(requested.PayoutId, 1, BankOutcome.Declined, BankErrorCodes.AccountClosed);
        harness.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Empty(await harness.Processor().ProcessDueAsync(CancellationToken.None));

        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Failed, "bank-declined", "account-closed", 1),
            (payout.Status, payout.FailureReason, payout.LastError, payout.Attempts));
        var message = Assert.Single(await harness.ResultsAsync());
        Assert.Equal("payout.failed.v1", message.EventName);
        using var payload = JsonDocument.Parse(message.Payload);
        Assert.Equal("bank-declined", payload.RootElement.GetProperty("reasonCode").GetString());
    }

    [Fact]
    public async Task A_503_is_retried_after_the_backoff_with_the_same_key()
    {
        await using var harness = new ProcessorHarness();
        var requested = await harness.RequestAsync();
        await harness.RoundAsync();

        await harness.AnswerAsync(requested.PayoutId, 1, BankOutcome.Unavailable);
        var waiting = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Pending, 1, "unavailable", false), (waiting.Status, waiting.Attempts, waiting.LastError, waiting.OutcomeUnknown));
        Assert.Equal(ProcessorHarness.Start.UtcDateTime.AddSeconds(2), waiting.NextAttemptAt);
        Assert.Empty(await harness.ResultsAsync()); // retries stay internal

        harness.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(await harness.Processor().ProcessDueAsync(CancellationToken.None)); // not due yet
        harness.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(PayoutAttemptOutcome.Requested, await harness.RoundAsync());
        await harness.AnswerAsync(requested.PayoutId, 2, BankOutcome.Accepted);

        Assert.Equal((PayoutStatus.Succeeded, 2), ((await harness.LoadAsync(requested.PayoutId)).Status, (await harness.LoadAsync(requested.PayoutId)).Attempts));
        var requests = await harness.BankRequestsAsync();
        Assert.Equal([1, 2], requests.Select(ProcessorHarness.AttemptOf));
        Assert.All(requests, request => Assert.Equal(requested.PayoutId.ToString(), request.Key)); // same key every attempt
        Assert.Equal(2, requests.Select(request => request.Id).Distinct().Count()); // one event per attempt
        Assert.Equal("payout.succeeded.v1", Assert.Single(await harness.ResultsAsync()).EventName);
    }

    [Fact]
    public async Task When_every_attempt_gets_a_503_the_payout_fails_with_attempts_exhausted()
    {
        await using var harness = new ProcessorHarness(); // 3 attempts
        var requested = await harness.RequestAsync();

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            Assert.Equal(PayoutAttemptOutcome.Requested, await harness.RoundAsync());
            await harness.AnswerAsync(requested.PayoutId, attempt, BankOutcome.Unavailable);
            harness.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Failed, "attempts-exhausted", 3), (payout.Status, payout.FailureReason, payout.Attempts));
        var message = Assert.Single(await harness.ResultsAsync());
        using var payload = JsonDocument.Parse(message.Payload);
        Assert.Equal(("attempts-exhausted", 3),
            (payload.RootElement.GetProperty("reasonCode").GetString(), payload.RootElement.GetProperty("attempts").GetInt32()));
    }

    [Fact]
    public async Task No_answer_by_the_deadline_records_a_timeout_and_asks_again_with_the_same_key_after_the_backoff()
    {
        await using var harness = new ProcessorHarness();
        var requested = await harness.RequestAsync();
        await harness.RoundAsync();

        harness.Clock.Advance(TimeSpan.FromSeconds(5)); // BankTimeout: the deadline
        Assert.Equal(PayoutAttemptOutcome.TimedOut, await harness.RoundAsync());

        var waiting = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Pending, 1, "timeout", true, (DateTime?)null),
            (waiting.Status, waiting.Attempts, waiting.LastError, waiting.OutcomeUnknown, waiting.AnswerDueAt));
        Assert.Equal(harness.Clock.GetUtcNow().UtcDateTime.AddSeconds(2), waiting.NextAttemptAt);
        Assert.Single(await harness.BankRequestsAsync()); // not asked again yet

        harness.Clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(PayoutAttemptOutcome.Requested, await harness.RoundAsync());
        var requests = await harness.BankRequestsAsync();
        Assert.Equal([1, 2], requests.Select(ProcessorHarness.AttemptOf));
        Assert.All(requests, request => Assert.Equal(requested.PayoutId.ToString(), request.Key));
    }

    [Fact]
    public async Task A_claimed_payout_is_not_taken_by_another_processor_until_its_lease_ends()
    {
        await using var harness = new ProcessorHarness();
        var requested = await harness.RequestAsync();

        // Processor A claims the payout and then "dies" before it does anything.
        PayoutClaim claimByA;
        await using (var scope = harness.Services.CreateAsyncScope())
        {
            claimByA = Assert.Single(await scope.ServiceProvider.GetRequiredService<IPayoutClaimStore>().ClaimDueAsync(
                "processor-a", 10, TimeSpan.FromSeconds(30), harness.Clock.GetUtcNow().UtcDateTime, CancellationToken.None));
        }

        var processorB = harness.Processor("processor-b");
        Assert.Empty(await processorB.ProcessDueAsync(CancellationToken.None));
        Assert.Empty(await harness.BankRequestsAsync());

        harness.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(PayoutAttemptOutcome.Requested, await harness.RoundAsync(processorB));

        // A comes back: its lease is gone, so it finds nothing to do.
        await using (var scope = harness.Services.CreateAsyncScope())
        {
            var runner = scope.ServiceProvider.GetRequiredService<PayoutAttemptRunner>();
            Assert.Equal(PayoutAttemptOutcome.LeaseLost, await runner.RunAsync(claimByA, CancellationToken.None));
        }

        Assert.Single(await harness.BankRequestsAsync());
        Assert.Equal(1, (await harness.LoadAsync(requested.PayoutId)).Attempts);
    }

    [Fact]
    public async Task A_round_takes_only_due_payouts_up_to_the_batch_size()
    {
        await using var harness = new ProcessorHarness();
        for (var i = 0; i < 12; i++)
        {
            await harness.RequestAsync();
        }

        var processor = harness.Processor();
        Assert.Equal(10, (await processor.ProcessDueAsync(CancellationToken.None)).Count);
        Assert.Equal(2, (await processor.ProcessDueAsync(CancellationToken.None)).Count);
        Assert.Empty(await processor.ProcessDueAsync(CancellationToken.None)); // all awaiting answers
        Assert.Equal(12, (await harness.BankRequestsAsync()).Count);
    }

    [Fact]
    public async Task An_answer_for_an_unknown_payout_is_ignored()
    {
        await using var harness = new ProcessorHarness();

        Assert.Equal(BankAnswerResult.UnknownPayout, await harness.AnswerAsync(Guid.NewGuid(), 1, BankOutcome.Accepted));
        Assert.Empty(await harness.OutboxAsync());
    }
}
