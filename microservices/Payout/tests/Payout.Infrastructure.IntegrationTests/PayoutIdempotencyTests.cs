using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Payout.Application.IntegrationEvents;
using Payout.Application.IntegrationEvents.Consumed;
using Payout.Application.UseCases.Payouts.Answers;
using Payout.Application.UseCases.Payouts.Processing;
using Payout.Domain.Payouts;
using Payout.Domain.SeedWork;
using Mehedi.EventBus;

namespace Payout.Infrastructure.IntegrationTests;

/// <summary>
/// The bank's answers on real PostgreSQL: answers that race each other or a processor, redelivered answers, and the
/// same key on every attempt. The fake bank's own idempotency is tested in the Partners service.
/// </summary>
[Collection(PostgresGroup.Name)]
[Trait("Category", "Integration")]
public sealed class PayoutIdempotencyTests(PostgresFixture database) : IAsyncLifetime
{
    public Task InitializeAsync() => database.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Concurrent_contradicting_answers_settle_the_payout_once()
    {
        await using var harness = new PostgresHarness(database);
        var requested = await harness.RequestAsync("ben-race");
        Assert.Equal([PayoutAttemptOutcome.Requested], await harness.Processor("processor-a").ProcessDueAsync(CancellationToken.None));

        // Twenty answers at once, half accepting, half declining: one wins, the others fail their save (Version and the
        // fenced lease token) or find the payout final (ignored or contradicting).
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(n => Task.Run(async () =>
        {
            try
            {
                return await harness.AnswerAsync(requested.PayoutId, 1, n % 2 == 0 ? BankOutcome.Accepted : BankOutcome.Declined);
            }
            catch (Exception exception) when (exception is ConcurrencyConflictException or DbUpdateException)
            {
                return BankAnswerResult.Ignored; // the consumer would retry it, and then ignore it
            }
        })));

        Assert.Equal(1, results.Count(result => result == BankAnswerResult.Applied));
        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.True(payout.IsFinal);
        var outcome = Assert.Single(await harness.OutboxAsync(), message => message.Topic == PayoutTopics.Results);
        Assert.Equal(payout.Status == PayoutStatus.Succeeded ? "payout.succeeded.v1" : "payout.failed.v1", outcome.EventName);
    }

    [Fact]
    public async Task An_answer_that_arrives_while_a_processor_holds_the_lease_wins()
    {
        await using var harness = new PostgresHarness(database);
        var requested = await harness.RequestAsync("ben-lease");
        await harness.Processor("processor-a").ProcessDueAsync(CancellationToken.None);
        harness.Clock.Advance(TimeSpan.FromSeconds(5)); // the answer deadline passes

        var claim = Assert.Single(await harness.ClaimAsync("processor-b", 10));
        await using var scope = harness.Services.CreateAsyncScope();
        var claims = scope.ServiceProvider.GetRequiredService<IPayoutClaimStore>();
        var loaded = await claims.LoadClaimedAsync(claim, CancellationToken.None);
        Assert.NotNull(loaded);

        Assert.Equal(BankAnswerResult.Applied, await harness.AnswerAsync(requested.PayoutId, 1, BankOutcome.Accepted));

        Assert.Equal(PayoutAdvance.TimedOut, loaded.Advance(harness.Now, PayoutRetryPolicy.Default, TimeSpan.FromSeconds(5), 0));
        claims.Release(loaded);
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() =>
            scope.ServiceProvider.GetRequiredService<Mehedi.Core.SharedKernel.IUnitOfWork>().SaveChangesAsync());

        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Succeeded, (string?)null), (payout.Status, payout.LastError));
        Assert.Single(await harness.OutboxAsync(), message => message.Topic == PayoutTopics.Results);
    }

    [Fact]
    public async Task A_timed_out_payout_is_asked_again_with_the_same_key_and_a_redelivered_answer_is_dropped()
    {
        await using var harness = new PostgresHarness(database); // 3 attempts, BankTimeout 5 s, no jitter
        var requested = await harness.RequestAsync("ben-timeout");
        var processor = harness.Processor("processor-a");

        await processor.ProcessDueAsync(CancellationToken.None);
        harness.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal([PayoutAttemptOutcome.TimedOut], await processor.ProcessDueAsync(CancellationToken.None));
        harness.Clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal([PayoutAttemptOutcome.Requested], await processor.ProcessDueAsync(CancellationToken.None));

        var requests = (await harness.OutboxAsync()).Where(message => message.Topic == PayoutTopics.BankPaymentRequests).ToList();
        Assert.Equal(2, requests.Count);
        Assert.All(requests, request => Assert.Equal(requested.PayoutId.ToString(), request.Key));

        // The bank's stored acceptance (given for the first attempt) arrives through the inbox, twice.
        var accepted = new BankPaymentAcceptedIntegrationEvent(requested.PayoutId, 1, "FB-KAFKA-1");
        Assert.Equal(DispatchOutcome.Handled,
            await harness.DispatchAsync("partners.bank-payment-accepted.v1", accepted, PayoutTopics.BankPaymentResults));
        await harness.DispatchAsync("partners.bank-payment-accepted.v1", accepted, PayoutTopics.BankPaymentResults);

        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Succeeded, 2, "FB-KAFKA-1"), (payout.Status, payout.Attempts, payout.BankReference));
        var result = Assert.Single(await harness.OutboxAsync(), message => message.Topic == PayoutTopics.Results);
        Assert.Equal(StableEventId.For("payout.succeeded.v1", requested.PayoutId), result.Id);
    }
}
