namespace Partners.Domain.BankPayments;

/// <summary>
/// How the fake bank misbehaves on purpose: the demo prefixes of the beneficiary reference, then random failures. Pure:
/// the random numbers are parameters, so a test picks the outcome.
/// </summary>
/// <remarks>
/// Prefixes (case-insensitive) ignore the random failures: <c>FAIL-</c> is always declined, <c>FLAKY-</c> is
/// unavailable on its first <see cref="FlakyFailures"/> calls and accepted after, <c>OK-</c> is always accepted. Any
/// other reference fails with probability <c>failureRate</c>; a <c>declineShare</c> of the failures are declines and the
/// rest are half "lost answer" (the bank pays, the answer never arrives) and half 503s.
/// </remarks>
public static class FakeBankRules
{
    /// <summary>Beneficiary reference prefix that is always declined (<c>account-closed</c>).</summary>
    public const string AlwaysDeclinePrefix = "FAIL-";

    /// <summary>Beneficiary reference prefix that fails transiently twice, then succeeds.</summary>
    public const string FlakyPrefix = "FLAKY-";

    /// <summary>Beneficiary reference prefix that always succeeds.</summary>
    public const string AlwaysSucceedPrefix = "OK-";

    /// <summary>How many calls of a <see cref="FlakyPrefix"/> payout are unavailable before it is accepted.</summary>
    public const int FlakyFailures = 2;

    /// <summary>The behaviour for call number <paramref name="calls"/> of a key.</summary>
    /// <param name="beneficiaryRef">The destination; only its prefix is looked at.</param>
    /// <param name="calls">Calls with this key so far, this one included.</param>
    /// <param name="failureRate">Share of random calls that fail, 0 to 1.</param>
    /// <param name="declineShare">Share of the failures that are declines, 0 to 1.</param>
    /// <param name="failureSample">A uniform random number in <c>[0, 1)</c>: fails when below <paramref name="failureRate"/>.</param>
    /// <param name="kindSample">A uniform random number in <c>[0, 1)</c>: picks the kind of failure.</param>
    public static BankBehaviour Decide(
        string beneficiaryRef, int calls, double failureRate, double declineShare, double failureSample, double kindSample)
    {
        ArgumentNullException.ThrowIfNull(beneficiaryRef);

        if (beneficiaryRef.StartsWith(AlwaysDeclinePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return BankBehaviour.Decline;
        }

        if (beneficiaryRef.StartsWith(FlakyPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return calls <= FlakyFailures ? BankBehaviour.Unavailable : BankBehaviour.Accept;
        }

        if (beneficiaryRef.StartsWith(AlwaysSucceedPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return BankBehaviour.Accept;
        }

        if (failureSample >= failureRate)
        {
            return BankBehaviour.Accept;
        }

        if (kindSample < declineShare)
        {
            return BankBehaviour.Decline;
        }

        var transient = (kindSample - declineShare) / Math.Max(1 - declineShare, double.Epsilon);
        return transient < 0.5 ? BankBehaviour.LoseAnswer : BankBehaviour.Unavailable;
    }
}
