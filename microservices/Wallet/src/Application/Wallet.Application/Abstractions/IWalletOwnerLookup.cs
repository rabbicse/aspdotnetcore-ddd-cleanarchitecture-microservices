using Wallet.Domain.Wallets;

namespace Wallet.Application.Abstractions;

/// <summary>
/// The live wallet of a user (port; <c>GET /api/wallets/me</c>). The owner id (the token's <c>sub</c>) is not the
/// shard key, so with several physical shards the wallet may be on any of them: the infrastructure asks every shard
/// (an indexed lookup on each, a handful at most) and keeps the preferred one (<see cref="Preferred"/>). With one
/// database it is <see cref="IWalletReadStore.GetWalletByOwnerAsync"/>.
/// </summary>
public interface IWalletOwnerLookup
{
    /// <summary>The live (not closed) wallet owned by <paramref name="ownerId"/> on any shard, or null.</summary>
    Task<WalletAccount?> FindLiveWalletAsync(string ownerId, CancellationToken cancellationToken);
}

/// <summary>Which of a user's live wallets is "mine", should there be several: an active one first, then the oldest.</summary>
public static class WalletOwnership
{
    /// <summary>The preferred of <paramref name="candidates"/> (each shard's own pick), or null when there is none.</summary>
    public static WalletAccount? Preferred(IEnumerable<WalletAccount?> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        return candidates
            .OfType<WalletAccount>()
            .Where(wallet => wallet.Status != WalletStatus.Closed)
            .OrderBy(wallet => wallet.Status == WalletStatus.Active ? 0 : 1)
            .ThenBy(wallet => wallet.OpenedOn)
            .ThenBy(wallet => wallet.Id)
            .FirstOrDefault();
    }
}

/// <summary>The application's default: one database, so the request's read store answers.</summary>
public sealed class ReadStoreWalletOwnerLookup(IWalletReadStore reads) : IWalletOwnerLookup
{
    public Task<WalletAccount?> FindLiveWalletAsync(string ownerId, CancellationToken cancellationToken) =>
        reads.GetWalletByOwnerAsync(ownerId, cancellationToken);
}
