namespace Payout.Application.IntegrationEvents;

/// <summary>The Kafka topics Payout publishes to and consumes from (docs/events.md, devops/kafka/topics.txt).</summary>
public static class PayoutTopics
{
    /// <summary>Payout's results (succeeded, failed), keyed by withdrawal id.</summary>
    public const string Results = "payout.results";

    /// <summary>Consumed: Wallet's payout requests, keyed by withdrawal id.</summary>
    public const string PayoutRequests = "payout.requests";

    /// <summary>Where Payout's consumer dead-letters a message after its last attempt (one per service).</summary>
    public const string DeadLetter = "payout.dlq";
}
