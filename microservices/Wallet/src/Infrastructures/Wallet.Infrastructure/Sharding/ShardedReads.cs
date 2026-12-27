using Microsoft.Extensions.DependencyInjection;
using Wallet.Application.Abstractions;
using Wallet.Domain.Wallets;
using Wallet.Infrastructure.Persistence.Reads;

namespace Wallet.Infrastructure.Sharding;

/// <summary>
/// <see cref="IWalletOwnerLookup"/> over every physical shard (scatter-gather, docs/design/11-postgres-sharding-plan.md
/// section 5): the owner id is not the shard key, so each shard is asked in a read scope of its own (its standby, with
/// the same miss fallback to its primary as every single-row read), all at once, and the preferred live wallet wins
/// (<see cref="WalletOwnership.Preferred"/>). With one physical shard the request's own read store answers, as before.
/// </summary>
/// <remarks>
/// A request whose <c>X-Read-After</c> wait fell back to the primary reads every shard's primary too. Plain reads in
/// their own transactions: nothing here holds a session, so PgBouncer's transaction mode is fine.
/// </remarks>
internal sealed class ShardedWalletOwnerLookup(
    ShardMap map, IServiceScopeFactory scopes, IWalletReadStore requestReads, ReadRoute route) : IWalletOwnerLookup
{
    public async Task<WalletAccount?> FindLiveWalletAsync(string ownerId, CancellationToken cancellationToken)
    {
        if (map.Shards.Count == 1)
        {
            return await requestReads.GetWalletByOwnerAsync(ownerId, cancellationToken).ConfigureAwait(false);
        }

        var found = await Task.WhenAll(map.Shards.Select(shard => FindOnAsync(shard, ownerId, cancellationToken)))
            .ConfigureAwait(false);
        return WalletOwnership.Preferred(found);
    }

    private async Task<WalletAccount?> FindOnAsync(PhysicalShard shard, string ownerId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateShardScope(shard);
        if (route.Source == ReadSource.Primary)
        {
            scope.ServiceProvider.GetRequiredService<ReadRoute>().ReadFromPrimary();
        }

        return await scope.ServiceProvider.GetRequiredService<IWalletReadStore>()
            .GetWalletByOwnerAsync(ownerId, cancellationToken).ConfigureAwait(false);
    }
}
