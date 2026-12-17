namespace Wallet.Application.Abstractions.Identity;

/// <summary>
/// Who is calling the use case. In Wallet.API it is the user of the access token; in Wallet.Worker it is the service
/// itself (<see cref="SystemCaller"/>).
/// </summary>
/// <remarks>
/// Ownership rule (docs/api.md, "Auth"): a customer may see and use only the wallet they own (its <c>OwnerId</c> is the
/// token's <c>sub</c>), its ledger and the transfers and withdrawals that touch it. An operator may see every wallet
/// (<c>wallet:read</c>) and also act on every wallet (<c>wallet:operate</c>). With auth off every caller is an
/// operator with both, so the API behaves as it did before ownership existed.
/// </remarks>
public interface ICurrentCaller
{
    /// <summary>The caller's user id (the token's <c>sub</c>), or null when there is no user (auth off, worker).</summary>
    string? Subject { get; }

    /// <summary>
    /// The caller may read every wallet, ledger, transfer and withdrawal: a token with <c>wallet:read</c> or
    /// <c>wallet:operate</c>, the service itself, or any caller with auth off.
    /// </summary>
    bool IsOperator { get; }

    /// <summary>
    /// The caller may top up, transfer from and withdraw from every wallet: a token with <c>wallet:operate</c>, the
    /// service itself, or any caller with auth off.
    /// </summary>
    bool CanOperateAnyWallet { get; }
}

/// <summary>The ownership checks every use case shares.</summary>
public static class CurrentCallerExtensions
{
    /// <summary>Whether the caller owns a resource of <paramref name="ownerId"/>. Never for an unowned resource or no user.</summary>
    public static bool Owns(this ICurrentCaller caller, string? ownerId)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return ownerId is not null && caller.Subject is not null
            && string.Equals(ownerId, caller.Subject, StringComparison.Ordinal);
    }

    /// <summary>Whether the caller may see a wallet (or what belongs to it) owned by <paramref name="ownerId"/>.</summary>
    public static bool CanRead(this ICurrentCaller caller, string? ownerId)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return caller.IsOperator || caller.Owns(ownerId);
    }

    /// <summary>Whether the caller may move money in or out of a wallet owned by <paramref name="ownerId"/>.</summary>
    public static bool CanOperate(this ICurrentCaller caller, string? ownerId)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return caller.CanOperateAnyWallet || caller.Owns(ownerId);
    }
}

/// <summary>The service acting on its own behalf (Wallet.Worker, tests): no user, full access.</summary>
public sealed class SystemCaller : ICurrentCaller
{
    public static readonly SystemCaller Instance = new();

    private SystemCaller()
    {
    }

    public string? Subject => null;

    public bool IsOperator => true;

    public bool CanOperateAnyWallet => true;
}
