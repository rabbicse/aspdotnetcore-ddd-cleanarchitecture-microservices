namespace Wallet.Application.IntegrationEvents;

/// <summary>The Kafka topics Wallet publishes to and consumes from (docs/events.md, devops/kafka/topics.txt).</summary>
public static class WalletTopics
{
    /// <summary>Wallet's own events (opened, topped up, transfers, withdrawals), keyed by wallet id.</summary>
    public const string WalletEvents = "wallet.events";

    /// <summary>Transfer screening requests for Screening, keyed by transfer id.</summary>
    public const string ScreeningRequests = "screening.requests";

    /// <summary>Payout requests for Payout, keyed by withdrawal id.</summary>
    public const string PayoutRequests = "payout.requests";

    /// <summary>Card charge requests for the card gateway in Partners, keyed by top-up id.</summary>
    public const string CardChargeRequests = "partners.card-charge-requests";

    /// <summary>Consumed: the card gateway's answers (approved, declined), keyed by top-up id.</summary>
    public const string CardChargeResults = "partners.card-charge-results";

    /// <summary>
    /// Consumed: KYC's customer events (Wallet handles <c>kyc.customer-verified.v1</c>, <c>-updated.v1</c>,
    /// <c>-rejected.v1</c> and <c>-deleted.v1</c>).
    /// </summary>
    public const string KycCustomers = "kyc.customers";

    /// <summary>Consumed: Screening's results (Wallet handles the transfer results).</summary>
    public const string ScreeningResults = "screening.results";

    /// <summary>Consumed: Payout's results.</summary>
    public const string PayoutResults = "payout.results";

    /// <summary>Where Wallet's consumer dead-letters a message after its last attempt (one per service).</summary>
    public const string DeadLetter = "wallet.dlq";
}
