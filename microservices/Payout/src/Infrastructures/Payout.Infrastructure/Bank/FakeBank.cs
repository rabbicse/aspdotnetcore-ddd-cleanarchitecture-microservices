using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Payout.Application.Abstractions.Bank;

namespace Payout.Infrastructure.Bank;

/// <summary>
/// The fake bank Payout pays withdrawals out to: fails about one call in five (<see cref="FakeBankOptions"/>), and
/// honours the idempotency key like a real payout API: once a key has been paid, every later call with it answers
/// with the same bank reference and pays nothing again. A decline for a key is final too. A call with a known key
/// but another amount or currency is refused (<see cref="KeyReused"/>).
/// </summary>
/// <remarks>
/// <para>It runs inside Payout.Worker and keeps its memory in the database (<see cref="FakeBankLedger"/>, table
/// <c>fake_bank.payments</c>), so the idempotency survives a restart, holds across several workers, and holds when a
/// second processor repeats a call whose lease expired while it was in flight.</para>
/// <para>A "timeout" is the dangerous kind of failure: the bank pays, records it, and its answer never arrives (it
/// hangs for <c>HangFor</c>, then throws <see cref="TimeoutException"/>; the processor gives up sooner). Asking again
/// with the same key returns the payment. A 503 (<c>unavailable</c>) pays nothing.</para>
/// <para>The beneficiary reference is never logged nor stored.</para>
/// </remarks>
public sealed partial class FakeBank : IBankClient
{
    /// <summary>Beneficiary reference prefix that is always declined (<c>account-closed</c>).</summary>
    public const string AlwaysDeclinePrefix = "FAIL-";

    /// <summary>Beneficiary reference prefix that fails transiently twice, then succeeds.</summary>
    public const string FlakyPrefix = "FLAKY-";

    /// <summary>Beneficiary reference prefix that always succeeds.</summary>
    public const string AlwaysSucceedPrefix = "OK-";

    /// <summary>How many calls of a <see cref="FlakyPrefix"/> payout fail before it succeeds.</summary>
    public const int FlakyFailures = 2;

    /// <summary>The decline code for a known key sent with another amount or currency (a real API's 422).</summary>
    public const string KeyReused = "idempotency-key-reused";

    private readonly FakeBankOptions _options;
    private readonly FakeBankLedger _ledger;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<FakeBank> _logger;
    private readonly Random _random;
    private readonly Lock _randomLock = new();

    public FakeBank(IOptions<FakeBankOptions> options, FakeBankLedger ledger, TimeProvider timeProvider, ILogger<FakeBank> logger)
        : this(options, ledger, timeProvider, logger, random: null)
    {
    }

    /// <summary>For tests: a <paramref name="random"/> with a known sequence.</summary>
    public FakeBank(
        IOptions<FakeBankOptions> options, FakeBankLedger ledger, TimeProvider timeProvider, ILogger<FakeBank> logger, Random? random)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _ledger = ledger;
        _timeProvider = timeProvider;
        _logger = logger;
        _random = random ?? (_options.Seed is { } seed ? new Random(seed) : new Random());
    }

    public async Task<BankPayoutResponse> PayAsync(BankPayoutRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var record = await _ledger.RecordCallAsync(request, Now(), cancellationToken).ConfigureAwait(false);

        if (record.Amount != request.Amount || !string.Equals(record.Currency, request.Currency, StringComparison.Ordinal))
        {
            LogKeyReused(_logger, request.IdempotencyKey);
            await AnswerDelayAsync(cancellationToken).ConfigureAwait(false);
            return BankPayoutResponse.Declined(KeyReused);
        }

        // A key that was paid or declined gets the same answer again (the bank's idempotency).
        if (record.Answer is { } earlier)
        {
            LogRepeated(_logger, request.IdempotencyKey, record.Calls, earlier.Outcome);
            await AnswerDelayAsync(cancellationToken).ConfigureAwait(false);
            return earlier;
        }

        var behaviour = Decide(request.BeneficiaryRef, record.Calls);
        if (behaviour == Behaviour.Hang)
        {
            // Paid, but the answer is lost: only a repeated call with the same key learns of the payment.
            await _ledger.SettleAsync(
                request.IdempotencyKey, BankPayoutResponse.Accepted(ReferenceFor(request.IdempotencyKey)), Now(), cancellationToken)
                .ConfigureAwait(false);
            LogHanging(_logger, request.IdempotencyKey);
            await Task.Delay(_options.HangFor, _timeProvider, cancellationToken).ConfigureAwait(false);
            throw new TimeoutException("The fake bank's answer was lost.");
        }

        BankPayoutResponse response = behaviour switch
        {
            Behaviour.Decline => BankPayoutResponse.Declined(BankErrorCodes.AccountClosed),
            Behaviour.Unavailable => BankPayoutResponse.Unavailable(),
            _ => BankPayoutResponse.Accepted(ReferenceFor(request.IdempotencyKey)),
        };

        // A 503 pays nothing and is not remembered; a definitive answer is, and the first one recorded wins.
        if (response.Outcome != BankOutcome.Unavailable)
        {
            response = await _ledger.SettleAsync(request.IdempotencyKey, response, Now(), cancellationToken).ConfigureAwait(false);
        }

        await AnswerDelayAsync(cancellationToken).ConfigureAwait(false);
        LogAnswered(_logger, request.IdempotencyKey, record.Calls, response.Outcome, response.Code);
        return response;
    }

    /// <summary>The bank's reference for a paid key: stable, so a repeated call returns the same one.</summary>
    public static string ReferenceFor(Guid idempotencyKey) =>
        "FB-" + idempotencyKey.ToString("N", CultureInfo.InvariantCulture)[..16].ToUpperInvariant();

    private DateTime Now() => _timeProvider.GetUtcNow().UtcDateTime;

    private Task AnswerDelayAsync(CancellationToken cancellationToken) =>
        _options.Latency > TimeSpan.Zero ? Task.Delay(_options.Latency, _timeProvider, cancellationToken) : Task.CompletedTask;

    private Behaviour Decide(string beneficiaryRef, int calls)
    {
        if (beneficiaryRef.StartsWith(AlwaysDeclinePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return Behaviour.Decline;
        }

        if (beneficiaryRef.StartsWith(FlakyPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return calls <= FlakyFailures ? Behaviour.Unavailable : Behaviour.Accept;
        }

        if (beneficiaryRef.StartsWith(AlwaysSucceedPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return Behaviour.Accept;
        }

        double failure, kind;
        lock (_randomLock)
        {
            failure = _random.NextDouble();
            kind = _random.NextDouble();
        }

        if (failure >= _options.FailureRate)
        {
            return Behaviour.Accept;
        }

        // Split the failures: declines first, then the transient ones half and half.
        if (kind < _options.DeclineShare)
        {
            return Behaviour.Decline;
        }

        var transient = (kind - _options.DeclineShare) / Math.Max(1 - _options.DeclineShare, double.Epsilon);
        return transient < 0.5 ? Behaviour.Hang : Behaviour.Unavailable;
    }

    private enum Behaviour
    {
        Accept,
        Decline,
        Unavailable,
        Hang,
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Fake bank: payout {PayoutId} call {Call} answered {Outcome} {Code}")]
    private static partial void LogAnswered(ILogger logger, Guid payoutId, int call, BankOutcome outcome, string? code);

    [LoggerMessage(Level = LogLevel.Information, Message = "Fake bank: payout {PayoutId} call {Call} repeats an answered key; same answer again ({Outcome}), nothing paid twice")]
    private static partial void LogRepeated(ILogger logger, Guid payoutId, int call, BankOutcome outcome);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Fake bank: payout {PayoutId} sent again with another amount or currency; refused")]
    private static partial void LogKeyReused(ILogger logger, Guid payoutId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Fake bank: payout {PayoutId} paid, but the answer is lost (simulated timeout)")]
    private static partial void LogHanging(ILogger logger, Guid payoutId);
}
