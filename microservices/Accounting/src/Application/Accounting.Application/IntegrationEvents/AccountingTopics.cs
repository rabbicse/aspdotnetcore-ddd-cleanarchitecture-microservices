namespace Accounting.Application.IntegrationEvents;

/// <summary>The Kafka topics Accounting consumes (docs/events.md, devops/kafka/topics.txt). It publishes none.</summary>
public static class AccountingTopics
{
    /// <summary>Wallet's outcomes: top-ups, transfers, withdrawals.</summary>
    public const string WalletEvents = "wallet.events";

    /// <summary>Wallet's transfer requests: the sender's funds are on hold.</summary>
    public const string ScreeningRequests = "screening.requests";

    /// <summary>Wallet's payout requests: the withdrawal's funds are on hold.</summary>
    public const string PayoutRequests = "payout.requests";

    /// <summary>Payout's results: the bank paid, or the payout failed.</summary>
    public const string PayoutResults = "payout.results";

    /// <summary>Where Accounting's consumer dead-letters a message after its last attempt (one per service).</summary>
    public const string DeadLetter = "accounting.dlq";
}
