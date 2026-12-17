namespace Wallet.Application.Idempotency;

/// <summary>How long idempotency keys live (configuration section <c>Idempotency</c>).</summary>
public sealed class IdempotencyOptions
{
    public const string SectionName = "Idempotency";

    /// <summary>
    /// How long a key answers after it was stored (default 24 hours, like Stripe's keys). After that the key is free
    /// again and the cleanup job deletes it: a client must not retry a request later than this.
    /// </summary>
    public TimeSpan KeyLifetime { get; set; } = TimeSpan.FromHours(24);

    /// <summary>
    /// How long a top-up in flight (card charged or being charged, credit not yet committed) holds its key (default 30
    /// seconds; longer than the card gateway's timeout). A retry within the lease is answered 409 "in progress"; after
    /// it, the retry resumes the top-up with the same top-up id.
    /// </summary>
    public TimeSpan InFlightLease { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The expired keys' cleanup (<c>Idempotency:Cleanup</c>).</summary>
    public IdempotencyCleanupOptions Cleanup { get; set; } = new();
}

/// <summary>The periodic deletion of expired idempotency keys (<c>Idempotency:Cleanup</c>).</summary>
public sealed class IdempotencyCleanupOptions
{
    /// <summary>Runs the cleanup in this host (on in Wallet.API; off in Testing).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The pause between two runs (default 15 minutes).</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Rows deleted per statement; a run repeats until a batch comes back short (default 1,000).</summary>
    public int BatchSize { get; set; } = 1_000;
}
