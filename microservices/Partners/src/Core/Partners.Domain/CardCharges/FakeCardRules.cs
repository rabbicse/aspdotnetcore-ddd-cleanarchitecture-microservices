namespace Partners.Domain.CardCharges;

/// <summary>
/// How the fake card gateway misbehaves on purpose: it declines a share of the new charges at random. Pure: the random
/// number is a parameter, so a test picks the outcome (as <see cref="BankPayments.FakeBankRules"/> does for the bank).
/// </summary>
public static class FakeCardRules
{
    /// <summary>Whether a new charge is declined (<see cref="CardDeclineReasons.CardDeclined"/>).</summary>
    /// <param name="declineRate">Share of new charges declined, 0 to 1 (0 approves every charge).</param>
    /// <param name="sample">A uniform random number in <c>[0, 1)</c>: declined when below <paramref name="declineRate"/>.</param>
    public static bool Declines(double declineRate, double sample) => sample < declineRate;
}
