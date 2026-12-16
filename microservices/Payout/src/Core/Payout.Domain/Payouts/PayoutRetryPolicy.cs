using Payout.Domain.SeedWork;

namespace Payout.Domain.Payouts;

/// <summary>
/// How often, and how far apart, a payout is tried against the bank after a transient failure: exponential backoff
/// with jitter, capped, up to <see cref="MaxAttempts"/> attempts in all.
/// </summary>
/// <remarks>
/// The delay before attempt <c>n + 1</c> (after <c>n</c> failed attempts) is
/// <c>min(MaxDelay, BaseDelay · 2^(n-1))</c>, scaled by a jitter factor in <c>[1 - Jitter, 1]</c> ("equal jitter" for
/// <see cref="Jitter"/> = 0.5), so payouts that failed together do not all come back at the same instant. The random
/// sample is a parameter, which keeps the schedule deterministic in tests.
/// </remarks>
public sealed record PayoutRetryPolicy
{
    public PayoutRetryPolicy(int maxAttempts, TimeSpan baseDelay, TimeSpan maxDelay, double jitter = 0.5)
    {
        if (maxAttempts < 1)
        {
            throw new DomainException("A payout needs at least one attempt.");
        }

        if (baseDelay <= TimeSpan.Zero || maxDelay < baseDelay)
        {
            throw new DomainException("The retry delays must be positive, and the maximum at least the base delay.");
        }

        if (jitter is < 0 or > 1)
        {
            throw new DomainException("The jitter is a fraction between 0 and 1.");
        }

        MaxAttempts = maxAttempts;
        BaseDelay = baseDelay;
        MaxDelay = maxDelay;
        Jitter = jitter;
    }

    /// <summary>The default: 5 attempts, 2 s, 4 s, 8 s, 16 s apart (before jitter), at most 5 minutes.</summary>
    public static PayoutRetryPolicy Default { get; } = new(5, TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(5));

    /// <summary>Attempts in all, the first included.</summary>
    public int MaxAttempts { get; }

    /// <summary>The delay after the first failed attempt (before jitter).</summary>
    public TimeSpan BaseDelay { get; }

    /// <summary>The longest delay between two attempts (before jitter).</summary>
    public TimeSpan MaxDelay { get; }

    /// <summary>How much of the delay is random: 0 for none, 0.5 for "equal jitter", 1 for "full jitter".</summary>
    public double Jitter { get; }

    /// <summary>The delay after <paramref name="failedAttempts"/> failed attempts.</summary>
    /// <param name="failedAttempts">Attempts made so far, all failed (1 or more).</param>
    /// <param name="randomSample">A uniform random number in <c>[0, 1)</c>.</param>
    public TimeSpan DelayAfter(int failedAttempts, double randomSample)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(failedAttempts, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(randomSample, 0d);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(randomSample, 1d);

        // 2^(n-1) without overflow: past 2^30 the cap has long been reached.
        var exponent = Math.Min(failedAttempts - 1, 30);
        var exponential = BaseDelay.Ticks * Math.Pow(2, exponent);
        var capped = Math.Min(exponential, MaxDelay.Ticks);
        var factor = 1 - (Jitter * randomSample);
        return TimeSpan.FromTicks((long)(capped * factor));
    }
}
