namespace KYC.Cache.Infrastructure.Services;

public sealed class CacheOptions
{
    public const string Name = "CacheOptions";

    /// <summary>
    /// How long an entry lives after it is written; reading it does not extend it. This bounds how stale a read can be
    /// if an invalidation is ever lost.
    /// </summary>
    public int ExpirationInSeconds { get; private init; }
}
