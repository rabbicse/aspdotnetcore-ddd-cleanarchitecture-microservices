namespace Partners.Application.IntegrationEvents;

/// <summary>The Kafka topics Partners publishes to and consumes from (docs/events.md, devops/kafka/topics.txt).</summary>
public static class PartnersTopics
{
    /// <summary>Consumed: Wallet's card charge requests, keyed by top-up id.</summary>
    public const string CardChargeRequests = "partners.card-charge-requests";

    /// <summary>The card gateway's answers (approved, declined), keyed by top-up id.</summary>
    public const string CardChargeResults = "partners.card-charge-results";

    /// <summary>Consumed: Payout's bank payment requests (one per attempt), keyed by payout id.</summary>
    public const string BankPaymentRequests = "partners.bank-payment-requests";

    /// <summary>The bank's answers (accepted, declined, unavailable), keyed by payout id.</summary>
    public const string BankPaymentResults = "partners.bank-payment-results";

    /// <summary>Where Partners' consumer dead-letters a message after its last attempt (one per service).</summary>
    public const string DeadLetter = "partners.dlq";
}
