namespace Payout.Infrastructure.Bank;

/// <summary>
/// The fake bank (<c>Payout:FakeBank</c>): an in-process stand-in for the payout partner that misbehaves on purpose.
/// </summary>
/// <remarks>
/// <para>About <see cref="FailureRate"/> of the calls (1 in 5 by default) fail. Of those, <see cref="DeclineShare"/>
/// are permanent declines (<c>account-closed</c>, never retried); the rest are transient, half of them a timeout (the
/// bank pays, then hangs for <see cref="HangFor"/>, longer than the processor's <c>BankTimeout</c>, so the answer is
/// lost and only a repeated call with the same key learns of the payment) and half a 503 (<c>unavailable</c>, nothing
/// paid).</para>
/// <para>Demo overrides, by beneficiary reference prefix (case-insensitive): <c>FAIL-</c> is always declined;
/// <c>FLAKY-</c> fails transiently (503) on the first two calls for a payout and succeeds on the third;
/// <c>OK-</c> always succeeds. They ignore the random failures.</para>
/// </remarks>
public sealed class FakeBankOptions
{
    public const string SectionName = "Payout:FakeBank";

    /// <summary>The share of calls that fail, 0 to 1. Default 0.2 (one in five).</summary>
    public double FailureRate { get; set; } = 0.2;

    /// <summary>The share of failures that are permanent declines, 0 to 1. Default 0.2.</summary>
    public double DeclineShare { get; set; } = 0.2;

    /// <summary>How long the bank takes to answer a normal call.</summary>
    public TimeSpan Latency { get; set; } = TimeSpan.FromMilliseconds(50);

    /// <summary>How long a "timeout" call hangs after paying (until the caller gives up); then its answer is lost.</summary>
    public TimeSpan HangFor { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>A seed for the random failures, for a reproducible run; none means a different run each time.</summary>
    public int? Seed { get; set; }
}
