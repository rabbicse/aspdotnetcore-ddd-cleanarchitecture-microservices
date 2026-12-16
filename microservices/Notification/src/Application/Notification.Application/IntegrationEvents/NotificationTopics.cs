namespace Notification.Application.IntegrationEvents;

/// <summary>The Kafka topics Notification consumes from (docs/events.md, devops/kafka/topics.txt). It publishes nothing.</summary>
public static class NotificationTopics
{
    /// <summary>Wallet's events: Notification handles all six.</summary>
    public const string WalletEvents = "wallet.events";

    /// <summary>KYC's customer events: Notification handles <c>kyc.customer-rejected.v1</c>.</summary>
    public const string KycCustomers = "kyc.customers";

    /// <summary>Where Notification's consumer dead-letters a message after its last attempt (one per service).</summary>
    public const string DeadLetter = "notification.dlq";
}
