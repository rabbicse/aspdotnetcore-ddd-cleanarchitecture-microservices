namespace Storyline.EndToEndTests;

/// <summary>
/// Where the stack under test lives. Each service has its own variable; an unset one falls back to the host port the
/// compose stack publishes (devops/README.md). The tests run only when at least one variable is set, so a plain
/// <c>dotnet test</c> without a stack skips them instead of failing.
/// </summary>
public static class StorylineEnvironment
{
    public const string KycVariable = "STORYLINE_KYC_URL";
    public const string WalletVariable = "STORYLINE_WALLET_URL";
    public const string ScreeningVariable = "STORYLINE_SCREENING_URL";
    public const string PayoutVariable = "STORYLINE_PAYOUT_URL";
    public const string SandboxVariable = "STORYLINE_SANDBOX_URL";
    public const string AccountingVariable = "STORYLINE_ACCOUNTING_URL";

    private static readonly string[] Variables = [KycVariable, WalletVariable, ScreeningVariable, PayoutVariable, SandboxVariable, AccountingVariable];

    /// <summary>True when at least one <c>STORYLINE_*_URL</c> variable is set.</summary>
    public static bool IsConfigured =>
        Variables.Any(variable => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(variable)));

    public static Uri Kyc => Url(KycVariable, "http://localhost:8080");

    public static Uri Wallet => Url(WalletVariable, "http://localhost:18081");

    public static Uri Screening => Url(ScreeningVariable, "http://localhost:18082");

    public static Uri Payout => Url(PayoutVariable, "http://localhost:18083");

    public static Uri Sandbox => Url(SandboxVariable, "http://localhost:18099");

    public static Uri Accounting => Url(AccountingVariable, "http://localhost:18087");

    /// <summary>
    /// The base address always ends with "/" and the tests use relative paths ("api/..."), so a base with a path works
    /// too: through the gateway, as in scale mode where the APIs have no host port (http://localhost:18090/wallet).
    /// </summary>
    private static Uri Url(string variable, string fallback)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        var url = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        return new Uri(url.EndsWith('/') ? url : url + "/");
    }
}

/// <summary>A [Fact] that is skipped (not failed) when no stack is configured (<see cref="StorylineEnvironment"/>).</summary>
public sealed class StorylineFactAttribute : FactAttribute
{
    public StorylineFactAttribute()
    {
        if (!StorylineEnvironment.IsConfigured)
        {
            Skip = $"Set {StorylineEnvironment.KycVariable} (for example http://localhost:8080) or another STORYLINE_*_URL " +
                   "variable to run the storyline against a running stack.";
        }
    }
}
