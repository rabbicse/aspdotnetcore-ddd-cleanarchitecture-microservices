using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Payout.Application.Abstractions.Bank;
using Payout.Application.IntegrationEvents;
using Payout.Application.UseCases.Payouts.Processing;
using Payout.Domain.Payouts;

namespace Payout.Infrastructure.UnitTests;

/// <summary>The processor end to end on SQLite: claim, bank call, outcome, outbox; with a fake clock and bank.</summary>
public class PayoutProcessorTests
{
    [Fact]
    public async Task An_accepted_payout_succeeds_and_publishes_payout_succeeded_through_the_outbox()
    {
        var bank = new ScriptedBank().Then(BankPayoutResponse.Accepted("FB-OK-1"));
        await using var harness = new ProcessorHarness(bank);
        var withdrawalId = Guid.NewGuid();
        var requested = await harness.RequestAsync(withdrawalId: withdrawalId);

        var outcomes = await harness.Processor().ProcessDueAsync(CancellationToken.None);

        Assert.Equal([PayoutAttemptOutcome.Succeeded], outcomes);
        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal(PayoutStatus.Succeeded, payout.Status);
        Assert.Equal(1, payout.Attempts);
        Assert.Equal("FB-OK-1", payout.BankReference);

        var call = Assert.Single(bank.Calls);
        Assert.Equal(requested.PayoutId, call.IdempotencyKey); // the bank's idempotency key is the payout id
        Assert.Equal((25_000L, "BDT"), (call.Amount, call.Currency));

        var message = Assert.Single(await harness.OutboxAsync());
        Assert.Equal(PayoutTopics.Results, message.Topic);
        Assert.Equal(withdrawalId.ToString(), message.Key);
        Assert.Equal("payout.succeeded.v1", message.EventName);
        using var payload = JsonDocument.Parse(message.Payload);
        Assert.Equal(requested.PayoutId, payload.RootElement.GetProperty("payoutId").GetGuid());
        Assert.Equal(withdrawalId, payload.RootElement.GetProperty("withdrawalId").GetGuid());
        Assert.Equal(1, payload.RootElement.GetProperty("attempts").GetInt32());
        Assert.Equal("FB-OK-1", payload.RootElement.GetProperty("bankReference").GetString());
        Assert.DoesNotContain("OK-0001", message.Payload, StringComparison.Ordinal); // no beneficiary in events
    }

    [Fact]
    public async Task A_decline_fails_the_payout_at_once_and_is_never_retried()
    {
        var bank = new ScriptedBank().Then(BankPayoutResponse.Declined(BankErrorCodes.AccountClosed));
        await using var harness = new ProcessorHarness(bank);
        var requested = await harness.RequestAsync();
        var processor = harness.Processor();

        Assert.Equal([PayoutAttemptOutcome.Failed], await processor.ProcessDueAsync(CancellationToken.None));
        harness.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Empty(await processor.ProcessDueAsync(CancellationToken.None));

        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Failed, "bank-declined", "account-closed", 1),
            (payout.Status, payout.FailureReason, payout.LastError, payout.Attempts));
        Assert.Single(bank.Calls);

        var message = Assert.Single(await harness.OutboxAsync());
        Assert.Equal("payout.failed.v1", message.EventName);
        using var payload = JsonDocument.Parse(message.Payload);
        Assert.Equal("bank-declined", payload.RootElement.GetProperty("reasonCode").GetString());
        Assert.Equal(1, payload.RootElement.GetProperty("attempts").GetInt32());
    }

    [Fact]
    public async Task A_transient_failure_is_retried_after_the_backoff_and_publishes_only_the_outcome()
    {
        var bank = new ScriptedBank().Then(BankPayoutResponse.Unavailable());
        await using var harness = new ProcessorHarness(bank);
        var requested = await harness.RequestAsync();
        var processor = harness.Processor();

        Assert.Equal([PayoutAttemptOutcome.RetryScheduled], await processor.ProcessDueAsync(CancellationToken.None));
        var waiting = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Pending, 1, "unavailable"), (waiting.Status, waiting.Attempts, waiting.LastError));
        Assert.Equal(ProcessorHarness.Start.UtcDateTime.AddSeconds(2), waiting.NextAttemptAt);
        Assert.Empty(await harness.OutboxAsync()); // retries stay internal

        harness.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(await processor.ProcessDueAsync(CancellationToken.None)); // not due yet

        harness.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal([PayoutAttemptOutcome.Succeeded], await processor.ProcessDueAsync(CancellationToken.None));

        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Succeeded, 2), (payout.Status, payout.Attempts));
        Assert.Equal(2, bank.Calls.Count);
        Assert.All(bank.Calls, call => Assert.Equal(requested.PayoutId, call.IdempotencyKey)); // same key on the retry
        Assert.Equal("payout.succeeded.v1", Assert.Single(await harness.OutboxAsync()).EventName);
    }

    [Fact]
    public async Task When_every_attempt_fails_the_payout_fails_with_attempts_exhausted()
    {
        var bank = new ScriptedBank()
            .Then(BankPayoutResponse.Unavailable())
            .ThenThrow(new HttpRequestException("connection reset"))
            .Then(BankPayoutResponse.Unavailable());
        await using var harness = new ProcessorHarness(bank);
        var requested = await harness.RequestAsync();
        var processor = harness.Processor();

        Assert.Equal([PayoutAttemptOutcome.RetryScheduled], await processor.ProcessDueAsync(CancellationToken.None));
        harness.Clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal([PayoutAttemptOutcome.RetryScheduled], await processor.ProcessDueAsync(CancellationToken.None));
        Assert.Equal("error", (await harness.LoadAsync(requested.PayoutId)).LastError);
        harness.Clock.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal([PayoutAttemptOutcome.Failed], await processor.ProcessDueAsync(CancellationToken.None));

        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Failed, "attempts-exhausted", 3), (payout.Status, payout.FailureReason, payout.Attempts));
        Assert.Equal(3, bank.Calls.Count);

        var message = Assert.Single(await harness.OutboxAsync());
        Assert.Equal("payout.failed.v1", message.EventName);
        using var payload = JsonDocument.Parse(message.Payload);
        Assert.Equal("attempts-exhausted", payload.RootElement.GetProperty("reasonCode").GetString());
        Assert.Equal(3, payload.RootElement.GetProperty("attempts").GetInt32());
    }

    [Fact]
    public async Task A_bank_that_does_not_answer_in_time_counts_as_a_transient_timeout()
    {
        var bank = new ScriptedBank().ThenHang();
        await using var harness = new ProcessorHarness(bank);
        var requested = await harness.RequestAsync();

        var round = harness.Processor().ProcessDueAsync(CancellationToken.None);
        await bank.Hanging.Task.WaitAsync(TimeSpan.FromSeconds(10));
        harness.Clock.Advance(TimeSpan.FromSeconds(5)); // the processor's BankTimeout

        Assert.Equal([PayoutAttemptOutcome.RetryScheduled], await round.WaitAsync(TimeSpan.FromSeconds(10)));
        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Pending, 1, "timeout"), (payout.Status, payout.Attempts, payout.LastError));
    }

    [Fact]
    public async Task A_claimed_payout_is_not_taken_by_another_processor_until_its_lease_ends()
    {
        var bank = new ScriptedBank();
        await using var harness = new ProcessorHarness(bank);
        var requested = await harness.RequestAsync();

        // Processor A claims the payout and then "dies" before calling the bank.
        PayoutClaim claimByA;
        await using (var scope = harness.Services.CreateAsyncScope())
        {
            claimByA = Assert.Single(await scope.ServiceProvider.GetRequiredService<IPayoutClaimStore>().ClaimDueAsync(
                "processor-a", 10, TimeSpan.FromSeconds(30), harness.Clock.GetUtcNow().UtcDateTime, CancellationToken.None));
        }

        var processorB = harness.Processor("processor-b");
        Assert.Empty(await processorB.ProcessDueAsync(CancellationToken.None));
        Assert.Empty(bank.Calls);

        harness.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal([PayoutAttemptOutcome.Succeeded], await processorB.ProcessDueAsync(CancellationToken.None));

        // A comes back: its lease is gone, so it finds nothing to do.
        await using (var scope = harness.Services.CreateAsyncScope())
        {
            var runner = scope.ServiceProvider.GetRequiredService<PayoutAttemptRunner>();
            Assert.Equal(PayoutAttemptOutcome.LeaseLost, await runner.RunAsync(claimByA, CancellationToken.None));
        }

        Assert.Single(bank.Calls);
        Assert.Equal(PayoutStatus.Succeeded, (await harness.LoadAsync(requested.PayoutId)).Status);
        Assert.Single(await harness.OutboxAsync());
    }

    [Fact]
    public async Task A_round_takes_only_due_payouts_up_to_the_batch_size()
    {
        await using var harness = new ProcessorHarness(new ScriptedBank());
        for (var i = 0; i < 12; i++)
        {
            await harness.RequestAsync();
        }

        var processor = harness.Processor();
        Assert.Equal(10, (await processor.ProcessDueAsync(CancellationToken.None)).Count);
        Assert.Equal(2, (await processor.ProcessDueAsync(CancellationToken.None)).Count);
        Assert.Empty(await processor.ProcessDueAsync(CancellationToken.None));
        Assert.Equal(12, (await harness.OutboxAsync()).Count);
    }

    [Fact]
    public async Task With_the_fake_bank_the_demo_prefixes_drive_the_outcome()
    {
        await using var harness = new ProcessorHarness(); // the real FakeBank (Payout:FakeBank defaults)
        var ok = await harness.RequestAsync("OK-demo-1");
        var declined = await harness.RequestAsync("FAIL-demo-2");
        var flaky = await harness.RequestAsync("FLAKY-demo-3");
        var processor = harness.Processor();

        // Retries follow the fake clock: 2 s, then 4 s.
        await processor.ProcessDueAsync(CancellationToken.None);
        harness.Clock.Advance(TimeSpan.FromSeconds(2));
        await processor.ProcessDueAsync(CancellationToken.None);
        harness.Clock.Advance(TimeSpan.FromSeconds(4));
        await processor.ProcessDueAsync(CancellationToken.None);

        Assert.Equal(PayoutStatus.Succeeded, (await harness.LoadAsync(ok.PayoutId)).Status);
        var failed = await harness.LoadAsync(declined.PayoutId);
        Assert.Equal((PayoutStatus.Failed, "bank-declined", 1), (failed.Status, failed.FailureReason, failed.Attempts));
        var recovered = await harness.LoadAsync(flaky.PayoutId);
        Assert.Equal((PayoutStatus.Succeeded, 3), (recovered.Status, recovered.Attempts));
    }
}
