namespace Wallet.Application.UseCases.Activity;

/// <summary>The activity feed's problem texts (the command, the query and the API share them).</summary>
public static class WalletActivityMessages
{
    public const string TurnedOff =
        "The activity feed is turned off on this deployment (WalletActivity:Enabled=false). The wallet's ledger, " +
        "transfers and withdrawals are still available.";

    public const string Unavailable = "The activity feed's store cannot be reached right now. Try again shortly.";
}
