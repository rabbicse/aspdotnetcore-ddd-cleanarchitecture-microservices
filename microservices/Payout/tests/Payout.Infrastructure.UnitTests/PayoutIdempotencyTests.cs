using Microsoft.Extensions.DependencyInjection;
using Payout.Application.Abstractions.Bank;
using Payout.Application.IntegrationEvents;
using Payout.Application.UseCases.Payouts.Answers;
using Payout.Application.UseCases.Payouts.Processing;
using Payout.Domain.Payouts;

namespace Payout.Infrastructure.UnitTests;

/// <summary>
/// The bank's payment is the one effect that cannot be undone: retries, late, repeated or stale answers, and an answer
/// racing a processor must never fail a payout the bank may have paid, nor publish a contradicting result.
/// </summary>
public class PayoutIdempotencyTests
{
    private static readonly Dictionary<string, string?> OneAttempt = new() { ["Payout:Processor:MaxAttempts"] = "1" };

    [Fact]
    public async Task A_timeout_on_the_last_attempt_does_not_fail_the_payout_but_asks_the_bank_again_with_the_same_key()
    {
        await using var harness = new ProcessorHarness(OneAttempt);
        var requested = await harness.RequestAsync();
        await harness.RoundAsync();
        harness.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(PayoutAttemptOutcome.TimedOut, await harness.RoundAsync());
        Assert.Empty(await harness.ResultsAsync()); // no payout.failed.v1: Wallet keeps the hold

        // The one allowed attempt is used up, but its outcome is unknown: asked again instead of failing.
        harness.Clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(PayoutAttemptOutcome.Requested, await harness.RoundAsync());
        // The bank had paid on the first request: it re-sends its stored answer (attempt 1) for the second.
        await harness.AnswerAsync(requested.PayoutId, 1, BankOutcome.Accepted, "FB-first");

        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Succeeded, 2, "FB-first", false),
            (payout.Status, payout.Attempts, payout.BankReference, payout.OutcomeUnknown));
        var requests = await harness.BankRequestsAsync();
        Assert.Equal(2, requests.Count);
        Assert.All(requests, request => Assert.Equal(requested.PayoutId.ToString(), request.Key));
        Assert.Equal("payout.succeeded.v1", Assert.Single(await harness.ResultsAsync()).EventName);
    }

    [Fact]
    public async Task A_late_acceptance_after_the_deadline_still_succeeds_the_payout()
    {
        await using var harness = new ProcessorHarness();
        var requested = await harness.RequestAsync();
        await harness.RoundAsync();
        harness.Clock.Advance(TimeSpan.FromSeconds(5));
        await harness.RoundAsync(); // timeout recorded

        Assert.Equal(BankAnswerResult.Applied, await harness.AnswerAsync(requested.PayoutId, 1, BankOutcome.Accepted));

        Assert.Equal(PayoutStatus.Succeeded, (await harness.LoadAsync(requested.PayoutId)).Status);
        harness.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Empty(await harness.Processor().ProcessDueAsync(CancellationToken.None));
        Assert.Single(await harness.BankRequestsAsync());
    }

    [Fact]
    public async Task A_stale_503_for_an_older_attempt_is_ignored()
    {
        await using var harness = new ProcessorHarness();
        var requested = await harness.RequestAsync();
        await harness.RoundAsync();
        harness.Clock.Advance(TimeSpan.FromSeconds(5));
        await harness.RoundAsync(); // attempt 1 timed out
        harness.Clock.Advance(TimeSpan.FromSeconds(2));
        await harness.RoundAsync(); // attempt 2 out

        Assert.Equal(BankAnswerResult.Ignored, await harness.AnswerAsync(requested.PayoutId, 1, BankOutcome.Unavailable));

        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Pending, 2, true, true),
            (payout.Status, payout.Attempts, payout.OutcomeUnknown, payout.IsAwaitingAnswer));
    }

    [Fact]
    public async Task A_definitive_503_on_the_last_attempt_still_fails_the_payout()
    {
        await using var harness = new ProcessorHarness(OneAttempt);
        var requested = await harness.RequestAsync();
        await harness.RoundAsync();

        await harness.AnswerAsync(requested.PayoutId, 1, BankOutcome.Unavailable);

        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Failed, "attempts-exhausted", false), (payout.Status, payout.FailureReason, payout.OutcomeUnknown));
    }

    [Fact]
    public async Task A_repeated_or_contradicting_answer_for_a_final_payout_changes_nothing()
    {
        await using var harness = new ProcessorHarness();
        var requested = await harness.RequestAsync();
        await harness.RoundAsync();
        await harness.AnswerAsync(requested.PayoutId, 1, BankOutcome.Accepted, "FB-1");

        Assert.Equal(BankAnswerResult.Ignored, await harness.AnswerAsync(requested.PayoutId, 1, BankOutcome.Accepted, "FB-1"));
        Assert.Equal(BankAnswerResult.Ignored, await harness.AnswerAsync(requested.PayoutId, 1, BankOutcome.Declined));

        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Succeeded, "FB-1"), (payout.Status, payout.BankReference));
        var result = Assert.Single(await harness.ResultsAsync());
        Assert.Equal(StableEventId.For("payout.succeeded.v1", requested.PayoutId), result.Id);
    }

    [Fact]
    public async Task An_answer_that_arrives_while_a_processor_holds_the_lease_wins_and_the_processor_loses_its_save()
    {
        await using var harness = new ProcessorHarness();
        var requested = await harness.RequestAsync();
        await harness.RoundAsync();
        harness.Clock.Advance(TimeSpan.FromSeconds(5)); // the deadline passes...

        // ...and a processor claims the payout to record the timeout, but the answer is recorded first.
        PayoutClaim claim;
        await using (var scope = harness.Services.CreateAsyncScope())
        {
            claim = Assert.Single(await scope.ServiceProvider.GetRequiredService<IPayoutClaimStore>().ClaimDueAsync(
                "processor-a", 10, TimeSpan.FromSeconds(30), harness.Clock.GetUtcNow().UtcDateTime, CancellationToken.None));
        }

        await using (var processorScope = harness.Services.CreateAsyncScope())
        {
            var claims = processorScope.ServiceProvider.GetRequiredService<IPayoutClaimStore>();
            var loaded = await claims.LoadClaimedAsync(claim, CancellationToken.None);
            Assert.NotNull(loaded);

            Assert.Equal(BankAnswerResult.Applied, await harness.AnswerAsync(requested.PayoutId, 1, BankOutcome.Accepted));

            // The processor's save, made with the lease it read, is refused: the answer ended the lease.
            loaded.RecordUnknownOutcome(BankErrorCodes.Timeout, harness.Clock.GetUtcNow().UtcDateTime,
                PayoutRetryPolicy.Default, 0);
            claims.Release(loaded);
            await Assert.ThrowsAnyAsync<Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException>(() =>
                processorScope.ServiceProvider.GetRequiredService<Mehedi.Core.SharedKernel.IUnitOfWork>().SaveChangesAsync());
        }

        // And a fresh processor round with that claim finds the lease gone.
        await using (var scope = harness.Services.CreateAsyncScope())
        {
            Assert.Equal(PayoutAttemptOutcome.LeaseLost,
                await scope.ServiceProvider.GetRequiredService<PayoutAttemptRunner>().RunAsync(claim, CancellationToken.None));
        }

        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Succeeded, (DateTime?)null), (payout.Status, payout.NextAttemptAt));
        Assert.Single(await harness.ResultsAsync());
    }

    [Fact]
    public async Task A_payout_that_is_final_is_never_asked_again_even_when_its_request_is_repeated()
    {
        await using var harness = new ProcessorHarness();
        var withdrawalId = Guid.NewGuid();
        var requested = await harness.RequestAsync("OK-once", withdrawalId);
        await harness.RoundAsync();
        await harness.AnswerAsync(requested.PayoutId, 1, BankOutcome.Accepted);

        var again = await harness.RequestAsync("OK-once", withdrawalId); // Wallet's request redelivered with a new event id
        harness.Clock.Advance(TimeSpan.FromHours(1));

        Assert.Equal((requested.PayoutId, false), (again.PayoutId, again.Created));
        Assert.Empty(await harness.Processor().ProcessDueAsync(CancellationToken.None));
        Assert.Single(await harness.BankRequestsAsync());
        Assert.Single(await harness.ResultsAsync());
    }
}
