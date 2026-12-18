namespace KYC.Write.Infrastructure.EventSourcing;

/// <summary>Settings of the event-sourced write side (section <c>EventSourcing</c>).</summary>
public sealed class EventSourcingOptions
{
    public const string SectionName = "EventSourcing";

    /// <summary>
    /// How long a reservation of an owner stays held by a customer whose stream does not exist yet (a registration
    /// between its two appends). After that the registration is taken to have died, and another may take the owner.
    /// </summary>
    public TimeSpan OwnerReservationGrace { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Copy the customers of the old relational tables into their streams before the host serves (the one-off import;
    /// idempotent, cheap when there is nothing to do).
    /// </summary>
    public bool ImportLegacyCustomers { get; set; }

    /// <summary>The publisher's settings.</summary>
    public PublisherOptions Publisher { get; set; } = new();
}

/// <summary>Settings of <see cref="Publishing.CustomerEventPublisher"/> (section <c>EventSourcing:Publisher</c>).</summary>
public sealed class PublisherOptions
{
    /// <summary>Run the publisher in this process (off in the in-process API tests).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The checkpoint's name: one per subscription.</summary>
    public string SubscriptionName { get; set; } = "kyc-customer-events";

    /// <summary>How long one replica holds the publishing lease without renewing it.</summary>
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The wait before trying again after a failure or while another replica holds the lease.</summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(5);
}
