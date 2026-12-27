using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Wallet.Infrastructure.Persistence;

namespace Wallet.Infrastructure.Sharding;

/// <summary>
/// The readiness check <c>db</c> (tag <c>ready</c>): whether this replica can serve. Every physical shard's primary
/// is asked (a connection and a round trip each, in a scope on that shard, all at once). All answer: healthy. Some do
/// not: <b>degraded</b>, which readiness still answers with <c>200</c>, because the customers of the other shards are
/// served and a balancer (the gateway, Kubernetes) must not take every replica out for one shard: each replica
/// sees the same shards, so all of them would go. None answers: unhealthy (<c>503</c>), the replica cannot serve
/// anyone. The data names each shard <c>up</c> or <c>down</c>; <see cref="EveryShardHealthCheck"/> fails on any one.
/// </summary>
internal sealed class ShardsHealthCheck(IServiceScopeFactory scopes) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var probe = await ShardProbe.RunAsync(scopes, cancellationToken).ConfigureAwait(false);
        if (probe.Down.Count == 0)
        {
            return HealthCheckResult.Healthy($"{probe.Data.Count} shard(s) answer.", probe.Data);
        }

        return probe.Down.Count < probe.Data.Count
            ? HealthCheckResult.Degraded(
                $"Shard(s) {string.Join(", ", probe.Down)} do not answer; the other shard(s) are served.", data: probe.Data)
            : new HealthCheckResult(context.Registration.FailureStatus, "No shard answers.", data: probe.Data);
    }
}

/// <summary>
/// The health check <c>shards</c> (tag <c>shards</c>, not part of readiness): unhealthy while any physical shard's
/// primary does not answer, with each shard <c>up</c> or <c>down</c> in its data. Served on <c>/health/shards</c>
/// (<see cref="ShardHealthEndpoints.MapShardHealth"/>) for dashboards, probes and drills.
/// </summary>
internal sealed class EveryShardHealthCheck(IServiceScopeFactory scopes) : IHealthCheck
{
    public const string Name = "shards";

    public const string Tag = "shards";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var probe = await ShardProbe.RunAsync(scopes, cancellationToken).ConfigureAwait(false);
        return probe.Down.Count == 0
            ? HealthCheckResult.Healthy($"{probe.Data.Count} shard(s) answer.", probe.Data)
            : new HealthCheckResult(context.Registration.FailureStatus, $"Shard(s) {string.Join(", ", probe.Down)} do not answer.", data: probe.Data);
    }
}

/// <summary>Asks every physical shard's primary at once whether it answers.</summary>
internal static class ShardProbe
{
    public static async Task<(IReadOnlyDictionary<string, object> Data, IReadOnlyList<string> Down)> RunAsync(
        IServiceScopeFactory scopes, CancellationToken cancellationToken)
    {
        var shards = scopes.Shards();
        var answers = await Task.WhenAll(shards.Select(shard => AnswersAsync(scopes, shard, cancellationToken))).ConfigureAwait(false);
        var data = new Dictionary<string, object>(StringComparer.Ordinal);
        var down = new List<string>();
        for (var i = 0; i < shards.Count; i++)
        {
            data[shards[i].Name] = answers[i] ? "up" : "down";
            if (!answers[i])
            {
                down.Add(shards[i].Name);
            }
        }

        return (data, down);
    }

    private static async Task<bool> AnswersAsync(IServiceScopeFactory scopes, PhysicalShard shard, CancellationToken cancellationToken)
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

/// <summary>The per-shard health endpoint of Wallet.API and Wallet.Worker.</summary>
public static class ShardHealthEndpoints
{
    /// <summary>
    /// <c>/health/shards</c>: <c>200</c> while every shard answers, <c>503</c> while one does not, with a JSON body
    /// naming each shard <c>up</c> or <c>down</c>. Not readiness: a replica stays ready while one shard is down.
    /// </summary>
    public static IEndpointConventionBuilder MapShardHealth(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        return endpoints.MapHealthChecks("/health/shards", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains(EveryShardHealthCheck.Tag),
            ResponseWriter = WriteAsync,
        });
    }

    private static Task WriteAsync(HttpContext context, HealthReport report)
    {
        var shards = report.Entries.Values.SelectMany(entry => entry.Data)
            .ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
        context.Response.ContentType = "application/json";
        return context.Response.WriteAsync(
            JsonSerializer.Serialize(new { status = report.Status.ToString(), shards }), context.RequestAborted);
    }
}
