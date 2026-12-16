using Payout.Domain.Payouts;

namespace Payout.Application.UseCases.Payouts.Processing;

/// <summary>
/// The durable payout processor (<c>Payout:Processor</c>): how it claims due payouts, how long it waits for the bank,
/// and how it retries transient failures.
/// </summary>
public sealed class PayoutProcessingOptions
{
    public const string SectionName = "Payout:Processor";

    /// <summary>Runs the processor (Payout.Worker). Off in Testing, where tests drive it by hand.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Attempts in all, the first included. After the last transient failure the payout fails
    /// (<c>attempts-exhausted</c>).</summary>
    public int MaxAttempts { get; set; } = 5;

    /// <summary>The delay after the first failed attempt; doubled after each further one.</summary>
    public TimeSpan BaseDelay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>The longest delay between two attempts.</summary>
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>The random share of each delay (0 none, 0.5 equal jitter, 1 full jitter).</summary>
    public double Jitter { get; set; } = 0.5;

    /// <summary>How long one call to the bank may take before it counts as a (transient) timeout.</summary>
    public TimeSpan BankTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a claimed payout stays reserved for its processor. Longer than <see cref="BankTimeout"/>, so
    /// only a processor that died loses its payouts to another.</summary>
    public TimeSpan Lease { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Payouts claimed (and processed concurrently) per round.</summary>
    public int BatchSize { get; set; } = 10;

    /// <summary>How long an idle processor waits before it looks for due payouts again.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    public PayoutRetryPolicy RetryPolicy() => new(MaxAttempts, BaseDelay, MaxDelay, Jitter);
}
