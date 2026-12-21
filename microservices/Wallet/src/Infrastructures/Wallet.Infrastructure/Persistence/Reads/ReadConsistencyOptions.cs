namespace Wallet.Infrastructure.Persistence.Reads;

/// <summary>Read-your-writes on the standby (<c>Wallet:ReadConsistency</c>).</summary>
public sealed class ReadConsistencyOptions
{
    public const string SectionName = "Wallet:ReadConsistency";

    /// <summary>PostgreSQL's limit for <c>WAIT FOR LSN ... TIMEOUT</c> (milliseconds, a 32-bit integer).</summary>
    public static readonly TimeSpan MaxWaitTimeout = TimeSpan.FromMilliseconds(int.MaxValue);

    /// <summary>
    /// How long a GET with <c>X-Read-After</c> waits for the standby before it reads from the primary instead
    /// (default 2 s). Keep it short: the request waits this long when the standby lags.
    /// </summary>
    public TimeSpan WaitTimeout { get; set; } = TimeSpan.FromSeconds(2);
}
