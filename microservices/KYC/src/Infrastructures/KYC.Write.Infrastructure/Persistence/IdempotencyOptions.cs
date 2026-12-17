using KYC.Application.Abstractions.Idempotency;

namespace KYC.Write.Infrastructure.Persistence;

/// <summary>Settings of the <c>Idempotency</c> section: how long keys live and how often the cleanup runs.</summary>
public sealed class IdempotencyOptions
{
    public const string SectionName = "Idempotency";

    /// <summary>How long a stored key answers retries before the cleanup may delete it (24 hours).</summary>
    public TimeSpan KeyLifetime { get; set; } = IdempotencyKeys.DefaultLifetime;

    /// <summary>How often the cleanup deletes expired keys (hourly).</summary>
    public TimeSpan CleanupInterval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Whether this process runs the cleanup (the API does; off in <c>Testing</c>).</summary>
    public bool CleanupEnabled { get; set; } = true;
}
