using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Wallet.Infrastructure.Sharding;

namespace Wallet.Infrastructure;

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
