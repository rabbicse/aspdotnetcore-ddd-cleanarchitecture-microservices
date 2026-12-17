using Microsoft.Extensions.DependencyInjection;
using Payout.Application.Abstractions.Bank;
using Payout.Application.IntegrationEvents;
using Payout.Application.UseCases.Payouts.Processing;
using Payout.Domain.Payouts;
using Payout.Infrastructure.Bank;

namespace Payout.Infrastructure.UnitTests;

/// <summary>
/// The bank call is the one effect that cannot be undone: retries, an expired lease and a crash between the call and
/// the commit must never pay twice, nor fail a payout the bank may have paid, nor publish a contradicting result.
/// </summary>
public class PayoutIdempotencyTests
{
    private static readonly Dictionary<string, string?> OneAttempt = new() { ["Payout:Processor:MaxAttempts"] = "1" };

    [Fact]
    public async Task A_lease_that_expires_mid_call_hands_the_payout_over_and_the_bank_pays_once()
    {
        var bank = new DelegatingBank();
        await using var harness = new ProcessorHarness(bank);
        var fakeBank = harness.NewFakeBank();
        var inFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stalled = 0;
        bank.Handler = async (request, cancellationToken) =>
        {
            var answer = await fakeBank.PayAsync(request, cancellationToken);
            if (Interlocked.Exchange(ref stalled, 1) == 0)
            {
                // Processor A stalls after the bank paid (a GC pause, a frozen VM), deaf to its own timeout.
                inFlight.SetResult();
                await resume.Task;
            }

            return answer;
        };
        var requested = await harness.RequestAsync("ben-lease");

        var roundA = harness.Processor("processor-a").ProcessDueAsync(CancellationToken.None);
        await inFlight.Task.WaitAsync(TimeSpan.FromSeconds(10));
        harness.Clock.Advance(TimeSpan.FromSeconds(31)); // A's 30 s lease runs out while its call is in flight

        // B takes the payout over and repeats the call with the same key: the bank answers as before.
        Assert.Equal([PayoutAttemptOutcome.Succeeded], await harness.Processor("processor-b").ProcessDueAsync(CancellationToken.None));

        // A wakes up: its save finds the lease gone and changes nothing.
        resume.SetResult();
        Assert.Equal([PayoutAttemptOutcome.LeaseLost], await roundA.WaitAsync(TimeSpan.FromSeconds(10)));

        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Succeeded, 2, FakeBank.ReferenceFor(requested.PayoutId)),
            (payout.Status, payout.Attempts, payout.BankReference));
        var payment = await harness.BankPaymentAsync(requested.PayoutId);
        Assert.Equal(("Accepted", 2), (payment!.Outcome, payment.Calls)); // two calls, one payment

        var message = Assert.Single(await harness.OutboxAsync());
        Assert.Equal("payout.succeeded.v1", message.EventName);
        Assert.Equal(StableEventId.For("payout.succeeded.v1", requested.PayoutId), message.Id);
    }

    [Fact]
    public async Task A_crash_between_the_bank_call_and_the_commit_on_the_last_attempt_is_resolved_with_the_original_answer()
    {
        var bank = new DelegatingBank();
        await using var harness = new ProcessorHarness(bank, OneAttempt);
        var before = harness.NewFakeBank(); // accepts
        using var crash = new CancellationTokenSource();
        bank.Handler = async (request, cancellationToken) =>
        {
            await before.PayAsync(request, cancellationToken);
            await crash.CancelAsync(); // the process dies after the bank paid, before anything is saved
            throw new OperationCanceledException(crash.Token);
        };
        var requested = await harness.RequestAsync("ben-crash");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => harness.Processor("processor-a").ProcessDueAsync(crash.Token));

        var orphan = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Pending, 1, true), (orphan.Status, orphan.Attempts, orphan.OutcomeUnknown));
        Assert.Empty(await harness.OutboxAsync());

        // After the restart: a new worker, a new bank instance (which would now decline), the lease run out. The one
        // allowed attempt is used up, but its outcome is unknown, so the payout is asked again instead of failing.
        var after = harness.NewFakeBank(new FakeBankOptions { FailureRate = 1, DeclineShare = 1, Latency = TimeSpan.Zero });
        bank.Handler = after.PayAsync;
        harness.Clock.Advance(TimeSpan.FromSeconds(30));

        Assert.Equal([PayoutAttemptOutcome.Succeeded], await harness.Processor("processor-b").ProcessDueAsync(CancellationToken.None));

        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Succeeded, 2, FakeBank.ReferenceFor(requested.PayoutId), false),
            (payout.Status, payout.Attempts, payout.BankReference, payout.OutcomeUnknown));
        var payment = await harness.BankPaymentAsync(requested.PayoutId);
        Assert.Equal(("Accepted", 2), (payment!.Outcome, payment.Calls));
        var message = Assert.Single(await harness.OutboxAsync());
        Assert.Equal(("payout.succeeded.v1", StableEventId.For("payout.succeeded.v1", requested.PayoutId)), (message.EventName, message.Id));
    }

    [Fact]
    public async Task A_timeout_on_the_last_attempt_does_not_fail_the_payout_but_asks_the_bank_again_with_the_same_key()
    {
        var bank = new ScriptedBank()
            .Then(BankPayoutResponse.Unavailable())
            .Then(BankPayoutResponse.Unavailable())
            .ThenHang(); // then accepted: the bank had paid on the call that timed out
        await using var harness = new ProcessorHarness(bank); // 3 attempts
        var requested = await harness.RequestAsync();
        var processor = harness.Processor();

        Assert.Equal([PayoutAttemptOutcome.RetryScheduled], await processor.ProcessDueAsync(CancellationToken.None));
        harness.Clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal([PayoutAttemptOutcome.RetryScheduled], await processor.ProcessDueAsync(CancellationToken.None));
        harness.Clock.Advance(TimeSpan.FromSeconds(4));
        var last = processor.ProcessDueAsync(CancellationToken.None);
        await bank.Hanging.Task.WaitAsync(TimeSpan.FromSeconds(10));
        harness.Clock.Advance(TimeSpan.FromSeconds(5)); // BankTimeout
        Assert.Equal([PayoutAttemptOutcome.RetryScheduled], await last.WaitAsync(TimeSpan.FromSeconds(10)));

        var waiting = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Pending, 3, "timeout", true),
            (waiting.Status, waiting.Attempts, waiting.LastError, waiting.OutcomeUnknown));
        Assert.Empty(await harness.OutboxAsync()); // no payout.failed.v1: Wallet keeps the hold

        harness.Clock.Advance(TimeSpan.FromSeconds(8));
        Assert.Equal([PayoutAttemptOutcome.Succeeded], await processor.ProcessDueAsync(CancellationToken.None));

        Assert.Equal((PayoutStatus.Succeeded, 4), ((await harness.LoadAsync(requested.PayoutId)).Status, bank.Calls.Count));
        Assert.All(bank.Calls, call => Assert.Equal(requested.PayoutId, call.IdempotencyKey));
        Assert.Equal("payout.succeeded.v1", Assert.Single(await harness.OutboxAsync()).EventName);
    }

    [Fact]
    public async Task An_unexpected_error_on_the_last_attempt_does_not_fail_the_payout_either()
    {
        var bank = new ScriptedBank()
            .ThenThrow(new HttpRequestException("connection reset"))
            .Then(BankPayoutResponse.Declined(BankErrorCodes.AccountClosed));
        await using var harness = new ProcessorHarness(bank, OneAttempt);
        var requested = await harness.RequestAsync();
        var processor = harness.Processor();

        Assert.Equal([PayoutAttemptOutcome.RetryScheduled], await processor.ProcessDueAsync(CancellationToken.None));
        harness.Clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal([PayoutAttemptOutcome.Failed], await processor.ProcessDueAsync(CancellationToken.None));

        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Failed, "bank-declined", 2), (payout.Status, payout.FailureReason, payout.Attempts));
        Assert.Equal(StableEventId.For("payout.failed.v1", requested.PayoutId), Assert.Single(await harness.OutboxAsync()).Id);
    }

    [Fact]
    public async Task A_definitive_503_on_the_last_attempt_still_fails_the_payout()
    {
        var bank = new ScriptedBank().Then(BankPayoutResponse.Unavailable());
        await using var harness = new ProcessorHarness(bank, OneAttempt);
        var requested = await harness.RequestAsync();

        Assert.Equal([PayoutAttemptOutcome.Failed], await harness.Processor().ProcessDueAsync(CancellationToken.None));

        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Failed, "attempts-exhausted", false), (payout.Status, payout.FailureReason, payout.OutcomeUnknown));
    }

    [Fact]
    public async Task A_payout_that_is_final_is_never_called_again_even_when_its_request_is_repeated()
    {
        await using var harness = new ProcessorHarness(); // the real FakeBank
        var withdrawalId = Guid.NewGuid();
        var requested = await harness.RequestAsync("OK-once", withdrawalId);
        await harness.Processor().ProcessDueAsync(CancellationToken.None);

        var again = await harness.RequestAsync("OK-once", withdrawalId); // Wallet's request redelivered with a new event id
        harness.Clock.Advance(TimeSpan.FromHours(1));

        Assert.Equal((requested.PayoutId, false), (again.PayoutId, again.Created));
        Assert.Empty(await harness.Processor().ProcessDueAsync(CancellationToken.None));
        Assert.Equal(1, (await harness.BankPaymentAsync(requested.PayoutId))!.Calls);
        Assert.Single(await harness.OutboxAsync());
        await using var scope = harness.Services.CreateAsyncScope();
        Assert.IsType<FakeBank>(scope.ServiceProvider.GetRequiredService<IBankClient>());
    }
}
