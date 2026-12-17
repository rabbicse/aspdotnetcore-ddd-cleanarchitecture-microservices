using Microsoft.EntityFrameworkCore;
using Payout.Application.Abstractions.Bank;
using Payout.Application.IntegrationEvents;
using Payout.Application.UseCases.Payouts.Processing;
using Payout.Domain.Payouts;
using Payout.Infrastructure.Bank;

namespace Payout.Infrastructure.IntegrationTests;

/// <summary>The fake bank's durable idempotency and the processor's lease handover on real PostgreSQL.</summary>
[Collection(PostgresGroup.Name)]
[Trait("Category", "Integration")]
public sealed class PayoutIdempotencyTests(PostgresFixture database) : IAsyncLifetime
{
    private static readonly FakeBankOptions NoLatency = new() { FailureRate = 0, Latency = TimeSpan.Zero };

    public Task InitializeAsync() => database.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Concurrent_calls_with_one_key_from_many_bank_instances_get_one_answer_and_pay_once()
    {
        var bank = new DelegatingBank();
        await using var harness = new PostgresHarness(database, bank);
        var request = new BankPayoutRequest(Guid.NewGuid(), 25_000, "BDT", "ben-race");

        // Half the instances would accept, half decline: whichever settles first decides for all.
        var answers = await Task.WhenAll(Enumerable.Range(0, 20).Select(n => Task.Run(() =>
            harness.NewFakeBank(new FakeBankOptions
                {
                    FailureRate = n % 2 == 0 ? 0 : 1,
                    DeclineShare = 1,
                    Latency = TimeSpan.Zero,
                })
                .PayAsync(request, CancellationToken.None))));

        Assert.Single(answers.Distinct());
        await using var dbContext = database.CreateDbContext();
        var payment = await dbContext.Set<FakeBankPayment>().AsNoTracking().SingleAsync();
        Assert.Equal((request.IdempotencyKey, 20), (payment.IdempotencyKey, payment.Calls));
        Assert.Equal(answers[0].Outcome.ToString(), payment.Outcome);
    }

    [Fact]
    public async Task A_lease_that_expires_mid_call_hands_the_payout_over_and_the_bank_pays_once()
    {
        var bank = new DelegatingBank();
        await using var harness = new PostgresHarness(database, bank);
        var fakeBank = harness.NewFakeBank(NoLatency);
        var inFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stalled = 0;
        bank.Handler = async (request, cancellationToken) =>
        {
            var answer = await fakeBank.PayAsync(request, cancellationToken);
            if (Interlocked.Exchange(ref stalled, 1) == 0)
            {
                inFlight.SetResult();
                await resume.Task; // processor A freezes after the bank paid
            }

            return answer;
        };
        var requested = await harness.RequestAsync("ben-lease");

        var roundA = harness.Processor("processor-a").ProcessDueAsync(CancellationToken.None);
        await inFlight.Task.WaitAsync(TimeSpan.FromSeconds(30));
        harness.Clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal([PayoutAttemptOutcome.Succeeded], await harness.Processor("processor-b").ProcessDueAsync(CancellationToken.None));
        resume.SetResult();
        Assert.Equal([PayoutAttemptOutcome.LeaseLost], await roundA.WaitAsync(TimeSpan.FromSeconds(30)));

        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Succeeded, 2, FakeBank.ReferenceFor(requested.PayoutId)),
            (payout.Status, payout.Attempts, payout.BankReference));
        await using var dbContext = database.CreateDbContext();
        var payment = await dbContext.Set<FakeBankPayment>().AsNoTracking().SingleAsync();
        Assert.Equal(("Accepted", 2), (payment.Outcome, payment.Calls));
        var message = Assert.Single(await harness.OutboxAsync());
        Assert.Equal(StableEventId.For("payout.succeeded.v1", requested.PayoutId), message.Id);
    }

    [Fact]
    public async Task A_crash_after_the_bank_paid_is_resolved_by_the_next_worker_with_the_original_answer()
    {
        var bank = new DelegatingBank();
        await using var harness = new PostgresHarness(database, bank);
        var before = harness.NewFakeBank(NoLatency);
        using var crash = new CancellationTokenSource();
        bank.Handler = async (request, cancellationToken) =>
        {
            await before.PayAsync(request, cancellationToken);
            await crash.CancelAsync();
            throw new OperationCanceledException(crash.Token);
        };
        var requested = await harness.RequestAsync("ben-crash");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => harness.Processor("processor-a").ProcessDueAsync(crash.Token));
        Assert.True((await harness.LoadAsync(requested.PayoutId)).OutcomeUnknown);

        // A new bank instance that would decline; the restarted worker asks it once the lease has run out.
        bank.Handler = harness.NewFakeBank(new FakeBankOptions { FailureRate = 1, DeclineShare = 1, Latency = TimeSpan.Zero }).PayAsync;
        harness.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal([PayoutAttemptOutcome.Succeeded], await harness.Processor("processor-b").ProcessDueAsync(CancellationToken.None));

        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Succeeded, FakeBank.ReferenceFor(requested.PayoutId)), (payout.Status, payout.BankReference));
        Assert.Single(await harness.OutboxAsync());
    }
}
