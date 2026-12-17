using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Yarp.ReverseProxy;
using Yarp.ReverseProxy.Model;

namespace Gateway.API.Health;

/// <summary>Which upstream services readiness depends on (configuration section <c>Health</c>).</summary>
public sealed class GatewayHealthOptions
{
    public const string SectionName = "Health";

    /// <summary>
    /// Clusters that must have a destination YARP's active health check has not marked unhealthy for the gateway to be
    /// ready. Empty by default: the stack runs any subset of services, and a route to a missing one simply answers 502.
    /// </summary>
    public string[] RequiredClusters { get; set; } = [];
}

/// <summary>
/// Readiness from YARP's active health checks: <c>Healthy</c> when every cluster has a destination that is healthy or
/// not yet probed, <c>Degraded</c> (still <c>200</c>) when some cluster has none, and <c>Unhealthy</c> (<c>503</c>)
/// only when one of <see cref="GatewayHealthOptions.RequiredClusters"/> has none. The data lists clusters by name and
/// state only, never destination addresses.
/// </summary>
public sealed class UpstreamHealthCheck(IProxyStateLookup proxyState, IOptions<GatewayHealthOptions> options) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var data = new Dictionary<string, object>(StringComparer.Ordinal);
        var down = new List<string>();
        foreach (var cluster in proxyState.GetClusters().OrderBy(cluster => cluster.ClusterId, StringComparer.Ordinal))
        {
            var destinations = cluster.Destinations.Values;
            var state = destinations.Count == 0 ? "no-destinations"
                : destinations.Any(d => d.Health.Active == DestinationHealth.Healthy) ? "healthy"
                : destinations.Any(d => d.Health.Active == DestinationHealth.Unknown) ? "unknown"
                : "unhealthy";
            data[cluster.ClusterId] = state;
            if (state is "unhealthy" or "no-destinations")
            {
                down.Add(cluster.ClusterId);
            }
        }

        var requiredDown = down.Intersect(options.Value.RequiredClusters, StringComparer.OrdinalIgnoreCase).ToList();
        var result = requiredDown.Count > 0
            ? HealthCheckResult.Unhealthy($"Required services down: {string.Join(", ", requiredDown)}", data: data)
            : down.Count > 0
                ? HealthCheckResult.Degraded($"Services down: {string.Join(", ", down)}", data: data)
                : HealthCheckResult.Healthy("Every service is reachable or not yet probed.", data);
        return Task.FromResult(result);
    }
}
