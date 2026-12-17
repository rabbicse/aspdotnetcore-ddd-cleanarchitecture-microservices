using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Payout.Application.Abstractions.Bank;

namespace Payout.Infrastructure.Bank;

/// <summary>
/// The fake bank Payout pays withdrawals out to: fails about one call in five (<see cref="FakeBankOptions"/>), and
/// honours the idempotency key like a real payout API: once a key has been paid, every later call with it answers
/// with the same bank reference and pays nothing again. A decline for a key is final too.
/// </summary>
/// <remarks>
/// It runs inside Payout.Worker and keeps its state in memory: a restarted worker gets a bank with no memory, which is
/// harmless here (no money moves). The beneficiary reference is never logged.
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

    private readonly FakeBankOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<FakeBank> _logger;
    private readonly Random _random;
    private readonly Lock _randomLock = new();
    private readonly ConcurrentDictionary<Guid, BankPayoutResponse> _final = new();
    private readonly ConcurrentDictionary<Guid, int> _calls = new();

    public FakeBank(IOptions<FakeBankOptions> options, TimeProvider timeProvider, ILogger<FakeBank> logger)
        : this(options, timeProvider, logger, random: null)
    {
    }

    /// <summary>For tests: a <paramref name="random"/> with a known sequence.</summary>
    public FakeBank(IOptions<FakeBankOptions> options, TimeProvider timeProvider, ILogger<FakeBank> logger, Random? random)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;
        _random = random ?? (_options.Seed is { } seed ? new Random(seed) : new Random());
    }

    public async Task<BankPayoutResponse> PayAsync(BankPayoutRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var calls = _calls.AddOrUpdate(request.IdempotencyKey, 1, (_, count) => count + 1);

        // A key that was paid or declined gets the same answer again (the bank's idempotency).
        if (_final.TryGetValue(request.IdempotencyKey, out var earlier))
        {
            LogRepeated(_logger, request.IdempotencyKey, earlier.Outcome);
            return earlier;
        }

        var behaviour = Decide(request.BeneficiaryRef, calls);
        if (behaviour == Behaviour.Hang)
        {
            LogHanging(_logger, request.IdempotencyKey);
            await Task.Delay(_options.HangFor, _timeProvider, cancellationToken).ConfigureAwait(false);
            return BankPayoutResponse.Unavailable(BankErrorCodes.Timeout);
        }

        if (_options.Latency > TimeSpan.Zero)
        {
            await Task.Delay(_options.Latency, _timeProvider, cancellationToken).ConfigureAwait(false);
        }

        BankPayoutResponse response = behaviour switch
        {
            Behaviour.Decline => BankPayoutResponse.Declined(BankErrorCodes.AccountClosed),
            Behaviour.Unavailable => BankPayoutResponse.Unavailable(),
            _ => BankPayoutResponse.Accepted(ReferenceFor(request.IdempotencyKey)),
        };

        if (response.Outcome != BankOutcome.Unavailable)
        {
            response = _final.GetOrAdd(request.IdempotencyKey, response);
        }

        LogAnswered(_logger, request.IdempotencyKey, calls, response.Outcome, response.Code);
        return response;
    }

    /// <summary>The bank's reference for a paid key: stable, so a repeated call returns the same one.</summary>
    public static string ReferenceFor(Guid idempotencyKey) =>
        "FB-" + idempotencyKey.ToString("N", CultureInfo.InvariantCulture)[..16].ToUpperInvariant();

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

    [LoggerMessage(Level = LogLevel.Debug, Message = "Fake bank: payout {PayoutId} already answered {Outcome}; same answer again")]
    private static partial void LogRepeated(ILogger logger, Guid payoutId, BankOutcome outcome);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Fake bank: payout {PayoutId} hangs (simulated timeout)")]
    private static partial void LogHanging(ILogger logger, Guid payoutId);
}
