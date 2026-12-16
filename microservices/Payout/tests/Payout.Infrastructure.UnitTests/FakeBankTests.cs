using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Payout.Application.Abstractions.Bank;
using Payout.Infrastructure.Bank;

namespace Payout.Infrastructure.UnitTests;

public class FakeBankTests
{
    /// <summary>A Random that returns the given samples in turn (then the last one forever).</summary>
    private sealed class SequenceRandom(params double[] samples) : Random
    {
        private int _next;

        public override double NextDouble() => samples[Math.Min(_next++, samples.Length - 1)];
    }

    private static FakeBank Bank(Random random, double failureRate = 0.2, double declineShare = 0.2, TimeProvider? time = null) =>
        new(Options.Create(new FakeBankOptions
            {
                FailureRate = failureRate,
                DeclineShare = declineShare,
                Latency = TimeSpan.Zero,
                HangFor = TimeSpan.FromSeconds(30),
            }),
            time ?? TimeProvider.System,
            NullLogger<FakeBank>.Instance,
            random);

    private static BankPayoutRequest Request(string beneficiaryRef = "ben-1", Guid? key = null) =>
        new(key ?? Guid.NewGuid(), 10_000, "BDT", beneficiaryRef);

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
    public async Task A_transient_failure_is_a_503_or_a_hang_until_the_caller_gives_up()
    {
        // Past the decline share: the upper half is a 503, the lower half hangs.
        var unavailable = await Bank(new SequenceRandom(0.1, 0.9)).PayAsync(Request(), CancellationToken.None);
        Assert.Equal((BankOutcome.Unavailable, "unavailable"), (unavailable.Outcome, unavailable.Code));

        var time = new FakeTimeProvider();
        using var timeout = new CancellationTokenSource();
        var hanging = Bank(new SequenceRandom(0.1, 0.3), time: time).PayAsync(Request(), timeout.Token);
        Assert.False(hanging.IsCompleted);
        await timeout.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hanging);
    }

    [Fact]
    public async Task About_one_call_in_five_fails()
    {
        var bank = Bank(new Random(42));

        var responses = await Task.WhenAll(Enumerable.Range(0, 2_000)
            .Select(_ => Task.Run(async () =>
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(1));
                try
                {
                    return (await bank.PayAsync(Request(), timeout.Token)).Outcome;
                }
                catch (OperationCanceledException)
                {
                    return BankOutcome.Unavailable; // a hang the caller gave up on
                }
            })));

        var failureRate = responses.Count(outcome => outcome != BankOutcome.Accepted) / (double)responses.Length;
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
    public async Task A_FLAKY_beneficiary_fails_transiently_twice_then_succeeds()
    {
        var bank = Bank(new SequenceRandom(0.0), failureRate: 1);
        var request = Request("FLAKY-42");

        var outcomes = new List<BankOutcome>();
        for (var call = 0; call < 4; call++)
        {
            outcomes.Add((await bank.PayAsync(request, CancellationToken.None)).Outcome);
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
