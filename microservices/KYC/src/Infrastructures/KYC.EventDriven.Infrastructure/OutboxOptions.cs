using System.ComponentModel.DataAnnotations;

namespace KYC.EventDriven.Infrastructure;

/// <summary>Settings of the outbox relay (configuration section <c>Messaging:Outbox</c>).</summary>
public sealed class OutboxOptions
{
    public const string SectionName = "Messaging:Outbox";

    /// <summary>Messages claimed per round.</summary>
    [Range(1, 1000)]
    public int BatchSize { get; set; } = 50;

    /// <summary>Runs the relay. Turn off in tests that have no database or broker.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>How long the relay sleeps when there is nothing to publish.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>How long a claimed message stays locked. Must exceed the time to publish a batch.</summary>
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Failed attempts after which a message is dead-lettered.</summary>
    [Range(1, 1000)]
    public int MaxAttempts { get; set; } = 10;

    /// <summary>Backoff after the first failure; it doubles each attempt up to <see cref="MaxBackoff"/>.</summary>
    public TimeSpan InitialBackoff { get; set; } = TimeSpan.FromSeconds(2);

    public TimeSpan MaxBackoff { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// How often the relay measures the backlog for the <c>kyc.outbox.*</c> gauges (one count query). It measures only
    /// while a metrics exporter collects those gauges.
    /// </summary>
    public TimeSpan MetricsInterval { get; set; } = TimeSpan.FromSeconds(15);
}
