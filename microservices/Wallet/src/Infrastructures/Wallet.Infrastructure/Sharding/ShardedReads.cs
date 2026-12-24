using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Wallet.Application.Abstractions;
using Wallet.Domain.Wallets;
using Wallet.Infrastructure.Persistence;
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

/// <summary>
/// The readiness check <c>db</c>: every physical shard's primary answers (a connection and a round trip each, in a
/// scope on that shard). One shard down makes Wallet not ready, since the requests of its customers would fail; the
/// data names each shard as <c>up</c> or <c>down</c>.
/// </summary>
internal sealed class ShardsHealthCheck(IServiceScopeFactory scopes) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var data = new Dictionary<string, object>(StringComparer.Ordinal);
        var down = new List<string>();
        foreach (var shard in scopes.Shards())
        {
            var up = await AnswersAsync(shard, cancellationToken).ConfigureAwait(false);
            data[shard.Name] = up ? "up" : "down";
            if (!up)
            {
                down.Add(shard.Name);
            }
        }

        return down.Count == 0
            ? HealthCheckResult.Healthy($"{data.Count} shard(s) answer.", data)
            : new HealthCheckResult(context.Registration.FailureStatus, $"Shard(s) {string.Join(", ", down)} do not answer.", data: data);
    }

    private async Task<bool> AnswersAsync(PhysicalShard shard, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateShardScope(shard);
            return await scope.ServiceProvider.GetRequiredService<WalletDbContext>().Database
                .CanConnectAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }
}
