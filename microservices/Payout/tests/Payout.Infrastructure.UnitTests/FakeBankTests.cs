using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Payout.Application.Abstractions.Bank;
using Payout.Infrastructure.Bank;

namespace Payout.Infrastructure.UnitTests;

public sealed class FakeBankTests : IAsyncDisposable
{
    private readonly FakeBankDatabase _database = new();

    /// <summary>A Random that returns the given samples in turn (then the last one forever).</summary>
    private sealed class SequenceRandom(params double[] samples) : Random
    {
        private int _next;

        public override double NextDouble() => samples[Math.Min(_next++, samples.Length - 1)];
    }

    /// <summary>A new bank over the shared database: a fresh instance is what a restarted worker gets.</summary>
    private FakeBank Bank(
        Random random, double failureRate = 0.2, double declineShare = 0.2, TimeProvider? time = null, TimeSpan? hangFor = null) =>
        new(Options.Create(new FakeBankOptions
            {
                FailureRate = failureRate,
                DeclineShare = declineShare,
                Latency = TimeSpan.Zero,
                HangFor = hangFor ?? TimeSpan.FromSeconds(30),
            }),
            _database.Ledger,
            time ?? TimeProvider.System,
            NullLogger<FakeBank>.Instance,
            random);

    private static BankPayoutRequest Request(string beneficiaryRef = "ben-1", Guid? key = null, long amount = 10_000) =>
        new(key ?? Guid.NewGuid(), amount, "BDT", beneficiaryRef);

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    [Fact]
    public async Task A_call_above_the_failure_rate_is_accepted_with_a_stable_reference()
    {
        var bank = Bank(new SequenceRandom(0.2, 0.0));
        var request = Request();

        var response = await bank.PayAsync(request, CancellationToken.None);

        Assert.Equal(BankOutcome.Accepted, response.Outcome);
        Assert.Equal(FakeBank.ReferenceFor(request.IdempotencyKey), response.BankReference);
    }

    [Fact]
    public async Task A_failure_in_the_decline_share_is_a_permanent_account_closed()
    {
        var bank = Bank(new SequenceRandom(0.1, 0.1));

        var response = await bank.PayAsync(Request(), CancellationToken.None);

        Assert.Equal((BankOutcome.Declined, "account-closed"), (response.Outcome, response.Code));
    }

    [Fact]
    public async Task A_503_pays_nothing_and_is_not_remembered()
    {
        var request = Request();

        var unavailable = await Bank(new SequenceRandom(0.1, 0.9)).PayAsync(request, CancellationToken.None);
        Assert.Equal((BankOutcome.Unavailable, "unavailable"), (unavailable.Outcome, unavailable.Code));
        Assert.Null((await _database.PaymentAsync(request.IdempotencyKey))!.Outcome);

        var retried = await Bank(new SequenceRandom(0.9)).PayAsync(request, CancellationToken.None);
        Assert.Equal(BankOutcome.Accepted, retried.Outcome);
    }

    [Fact]
    public async Task A_timeout_pays_but_loses_the_answer_and_the_retry_with_the_same_key_learns_of_the_payment()
    {
        var time = new FakeTimeProvider();
        var request = Request();
        using var callerGivesUp = new CancellationTokenSource();

        // Past the decline share, the lower half of the transient failures hangs.
        var hanging = Bank(new SequenceRandom(0.1, 0.3), time: time).PayAsync(request, callerGivesUp.Token);
        Assert.False(hanging.IsCompleted);
        await callerGivesUp.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hanging);

        var payment = await _database.PaymentAsync(request.IdempotencyKey);
        Assert.Equal(("Accepted", 1), (payment!.Outcome, payment.Calls)); // the money left

        // Even a call that would be declined now gets the original answer.
        var retried = await Bank(new SequenceRandom(0.1, 0.1), time: time).PayAsync(request, CancellationToken.None);
        Assert.Equal((BankOutcome.Accepted, FakeBank.ReferenceFor(request.IdempotencyKey)), (retried.Outcome, retried.BankReference));
        Assert.Equal(2, (await _database.PaymentAsync(request.IdempotencyKey))!.Calls);
    }

    [Fact]
    public async Task A_hang_the_caller_waits_out_ends_in_a_TimeoutException()
    {
        var bank = Bank(new SequenceRandom(0.1, 0.3), hangFor: TimeSpan.Zero);

        await Assert.ThrowsAsync<TimeoutException>(() => bank.PayAsync(Request(), CancellationToken.None));
    }

    [Fact]
    public async Task About_one_call_in_five_fails()
    {
        var bank = Bank(new Random(42), hangFor: TimeSpan.Zero);
        var outcomes = new List<BankOutcome>();

        for (var call = 0; call < 2_000; call++)
        {
            try
            {
                outcomes.Add((await bank.PayAsync(Request(), CancellationToken.None)).Outcome);
            }
            catch (TimeoutException)
            {
                outcomes.Add(BankOutcome.Unavailable); // the answer was lost: a failure as the caller sees it
            }
        }

        var failureRate = outcomes.Count(outcome => outcome != BankOutcome.Accepted) / (double)outcomes.Count;
        Assert.InRange(failureRate, 0.16, 0.24);
    }

    [Fact]
    public async Task The_idempotency_key_makes_a_repeated_call_answer_the_same_and_pay_once()
    {
        var bank = Bank(new SequenceRandom(0.9, 0.0, 0.0, 0.0)); // first call accepted; later samples would fail
        var request = Request();

        var first = await bank.PayAsync(request, CancellationToken.None);
        var again = await bank.PayAsync(request, CancellationToken.None);

        Assert.Equal(BankOutcome.Accepted, again.Outcome);
        Assert.Equal(first.BankReference, again.BankReference);
    }

    [Fact]
    public async Task A_new_bank_instance_replays_the_answers_of_the_old_one()
    {
        var paid = Request();
        var declined = Request();
        var before = Bank(new SequenceRandom(0.9, 0.0, 0.1, 0.1)); // accept the first, decline the second
        var firstPaid = await before.PayAsync(paid, CancellationToken.None);
        var firstDeclined = await before.PayAsync(declined, CancellationToken.None);

        // "Restart": a new instance, with randomness that would now decline and accept the other way round.
        var after = Bank(new SequenceRandom(0.1, 0.1, 0.9, 0.0));

        Assert.Equal(firstPaid, await after.PayAsync(paid, CancellationToken.None));
        Assert.Equal(firstDeclined, await after.PayAsync(declined, CancellationToken.None));
        var payment = await _database.PaymentAsync(paid.IdempotencyKey);
        Assert.Equal(("Accepted", FakeBank.ReferenceFor(paid.IdempotencyKey), 2), (payment!.Outcome, payment.BankReference, payment.Calls));
    }

    [Fact]
    public async Task Calls_with_one_key_from_two_bank_instances_get_one_answer()
    {
        var request = Request();
        var fromA = Bank(new SequenceRandom(0.9));        // would accept
        var fromB = Bank(new SequenceRandom(0.1, 0.1));   // would decline

        var answers = new[]
        {
            await fromA.PayAsync(request, CancellationToken.None),
            await fromB.PayAsync(request, CancellationToken.None),
        };
        var settled = await _database.Ledger.SettleAsync(
            request.IdempotencyKey, BankPayoutResponse.Declined("account-closed"), DateTime.UtcNow, CancellationToken.None);

        Assert.All(answers, answer => Assert.Equal(BankOutcome.Accepted, answer.Outcome));
        Assert.Equal(BankOutcome.Accepted, settled.Outcome); // the first definitive answer wins
    }

    [Fact]
    public async Task A_known_key_with_another_amount_is_refused_and_pays_nothing()
    {
        var bank = Bank(new SequenceRandom(0.1, 0.9), failureRate: 1); // the first call gets a 503
        var request = Request();
        await bank.PayAsync(request, CancellationToken.None);

        var reused = await bank.PayAsync(request with { Amount = 99_999 }, CancellationToken.None);

        Assert.Equal((BankOutcome.Declined, FakeBank.KeyReused), (reused.Outcome, reused.Code));
        Assert.Null((await _database.PaymentAsync(request.IdempotencyKey))!.Outcome);
    }

    [Theory]
    [InlineData("FAIL-1234")]
    [InlineData("fail-abc")]
    public async Task A_FAIL_beneficiary_is_always_declined(string beneficiaryRef)
    {
        var bank = Bank(new SequenceRandom(0.99), failureRate: 0);

        var response = await bank.PayAsync(Request(beneficiaryRef), CancellationToken.None);

        Assert.Equal((BankOutcome.Declined, "account-closed"), (response.Outcome, response.Code));
    }

    [Fact]
    public async Task A_FLAKY_beneficiary_fails_transiently_twice_then_succeeds_even_across_a_restart()
    {
        var request = Request("FLAKY-42");

        var outcomes = new List<BankOutcome>();
        for (var call = 0; call < 4; call++)
        {
            // A new instance per call: the call count is durable too.
            outcomes.Add((await Bank(new SequenceRandom(0.0), failureRate: 1).PayAsync(request, CancellationToken.None)).Outcome);
        }

        Assert.Equal([BankOutcome.Unavailable, BankOutcome.Unavailable, BankOutcome.Accepted, BankOutcome.Accepted], outcomes);
    }

    [Fact]
    public async Task An_OK_beneficiary_always_succeeds()
    {
        var bank = Bank(new SequenceRandom(0.0), failureRate: 1);

        Assert.Equal(BankOutcome.Accepted, (await bank.PayAsync(Request("OK-7"), CancellationToken.None)).Outcome);
    }
}
