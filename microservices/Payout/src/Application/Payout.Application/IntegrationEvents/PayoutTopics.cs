namespace Payout.Application.IntegrationEvents;

/// <summary>The Kafka topics Payout publishes to and consumes from (docs/events.md, devops/kafka/topics.txt).</summary>
public static class PayoutTopics
{
    /// <summary>Payout's results (succeeded, failed), keyed by withdrawal id.</summary>
    public const string Results = "payout.results";

    /// <summary>Payout's requests to the bank (one per attempt), keyed by payout id: the Partners service's fake bank reads them.</summary>
    public const string BankPaymentRequests = "partners.bank-payment-requests";

    /// <summary>Consumed: the bank's answers (accepted, declined, unavailable), keyed by payout id.</summary>
    public const string BankPaymentResults = "partners.bank-payment-results";

    /// <summary>Consumed: Wallet's payout requests, keyed by withdrawal id.</summary>
    public const string PayoutRequests = "payout.requests";

    /// <summary>Where Payout's consumer dead-letters a message after its last attempt (one per service).</summary>
    public const string DeadLetter = "payout.dlq";
}
