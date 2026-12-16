namespace Screening.Application.IntegrationEvents;

/// <summary>The Kafka topics Screening publishes to and consumes from (docs/events.md, devops/kafka/topics.txt).</summary>
public static class ScreeningTopics
{
    /// <summary>Screening's results: customer results keyed by customer id, transfer results keyed by transfer id.</summary>
    public const string Results = "screening.results";

    /// <summary>Consumed: KYC's customer events (Screening handles created and updated).</summary>
    public const string KycCustomers = "kyc.customers";

    /// <summary>Consumed: Wallet's transfer screening requests, keyed by transfer id.</summary>
    public const string ScreeningRequests = "screening.requests";

    /// <summary>Where Screening's consumer dead-letters a message after its last attempt (one per service).</summary>
    public const string DeadLetter = "screening.dlq";
}
