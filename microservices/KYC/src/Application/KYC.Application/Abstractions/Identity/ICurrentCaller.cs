namespace KYC.Application.Abstractions.Identity;

/// <summary>
/// Who is calling the use case. In the API it is the user of the access token; in KYC.Worker and in background jobs
/// it is the service itself (<see cref="SystemCaller"/>).
/// </summary>
/// <remarks>
/// Ownership rule (docs/api.md, "Authentication"): a customer may read and change only the customer record they
/// registered, its documents and their own background jobs; an operator (a token with <c>kyc:read</c> or
/// <c>kyc:review</c>) and the service itself may act on any. With auth off every caller is treated as an operator, so
/// the API behaves as it did before ownership existed.
/// </remarks>
public interface ICurrentCaller
{
    /// <summary>The caller's user id (the token's <c>sub</c>), or null when there is no user (auth off, worker, jobs).</summary>
    string? UserId { get; }

    /// <summary>The caller may act on every customer: an operator, the service itself, or any caller with auth off.</summary>
    bool HasFullAccess { get; }
}

/// <summary>The ownership checks every use case shares.</summary>
public static class CurrentCallerExtensions
{
    /// <summary>
    /// Whether the caller may see or change a resource owned by <paramref name="ownerId"/>: always with full access,
    /// otherwise only when the caller is that owner. An unowned resource (null owner) is for operators only.
    /// </summary>
    public static bool CanAccess(this ICurrentCaller caller, string? ownerId)
    {
        ArgumentNullException.ThrowIfNull(caller);

        return caller.HasFullAccess
            || (caller.UserId is not null && ownerId is not null && string.Equals(caller.UserId, ownerId, StringComparison.Ordinal));
    }
}

/// <summary>The service acting on its own behalf (KYC.Worker, background jobs, tests): no user, full access.</summary>
public sealed class SystemCaller : ICurrentCaller
{
    public static readonly SystemCaller Instance = new();

    private SystemCaller()
    {
    }

    public string? UserId => null;

    public bool HasFullAccess => true;
}
