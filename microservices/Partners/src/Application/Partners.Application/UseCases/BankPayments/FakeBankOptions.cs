namespace Partners.Application.UseCases.BankPayments;

/// <summary>
/// The fake bank (<c>Partners:Bank</c>): fails about <see cref="FailureRate"/> of the calls (1 in 5 by default). Of
/// those, <see cref="DeclineShare"/> are permanent declines (<c>account-closed</c>); the rest are transient, half a
/// "lost answer" (the bank pays and remembers it, but sends nothing: Payout's answer timeout, an unknown outcome) and
/// half a 503 (<c>unavailable</c>, nothing paid). The demo prefixes of <c>FakeBankRules</c> ignore them.
/// </summary>
public sealed class FakeBankOptions
{
    public const string SectionName = "Partners:Bank";

    /// <summary>The share of calls that fail, 0 to 1. Default 0.2 (one in five).</summary>
    public double FailureRate { get; set; } = 0.2;

    /// <summary>The share of failures that are permanent declines, 0 to 1. Default 0.2.</summary>
    public double DeclineShare { get; set; } = 0.2;

    /// <summary>A seed for the random failures, for a reproducible run; none means a different run each time.</summary>
    public int? Seed { get; set; }
}
