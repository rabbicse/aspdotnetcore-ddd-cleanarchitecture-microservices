using Payout.Domain.Payouts;

namespace Payout.Application.UseCases.Payouts.Processing;

/// <summary>
/// The durable payout processor (<c>Payout:Processor</c>): how it claims due payouts, how long it waits for the bank's
/// answer (on Kafka), and how it retries transient failures and unknown outcomes.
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

    /// <summary>
    /// How long an attempt waits for the bank's answer on <c>partners.bank-payment-results</c> (two Kafka hops and two
    /// outbox relays included). Without an answer by then the outcome is unknown (<c>timeout</c>): the payout is asked
    /// again with the same key after the backoff, never failed.
    /// </summary>
    public TimeSpan BankTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long a claimed payout stays reserved for its processor (one round: a claim and one save), so only
    /// a processor that died loses its payouts to another.</summary>
    public TimeSpan Lease { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Payouts claimed (and processed concurrently) per round.</summary>
    public int BatchSize { get; set; } = 10;

    /// <summary>How long an idle processor waits before it looks for due payouts again.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    public PayoutRetryPolicy RetryPolicy() => new(MaxAttempts, BaseDelay, MaxDelay, Jitter);
}
