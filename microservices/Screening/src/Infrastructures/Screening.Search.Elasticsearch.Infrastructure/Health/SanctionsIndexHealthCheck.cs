using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Screening.Application.UseCases.Sanctions.Queries;
using Screening.Application.UseCases.Sanctions.Repositories;

namespace Screening.Search.Elasticsearch.Infrastructure.Health;

/// <summary>
/// Screening.Worker's readiness: healthy only while the sanctions index holds the same list as the table (the CDC
/// snapshot was indexed and no change is pending). While it is behind, or Elasticsearch is down, customer screening
/// waits (retries) and this check is unhealthy, so the worker reads "not ready".
/// </summary>
public sealed class SanctionsIndexHealthCheck(IServiceScopeFactory scopes) : IHealthCheck
{
    public const string Name = "sanctions-index";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var readiness = scope.ServiceProvider.GetRequiredService<SanctionsIndexReadiness>();
        try
        {
            var sync = await readiness.CheckAsync(cancellationToken).ConfigureAwait(false);
            var data = new Dictionary<string, object>
            {
                ["tableCount"] = sync.Table.Count,
                ["tableVersionSum"] = sync.Table.VersionSum,
                ["indexCount"] = sync.Index.Count,
                ["indexVersionSum"] = sync.Index.VersionSum,
            };
            return sync.InSync
                ? HealthCheckResult.Healthy("The sanctions index is in step with the table.", data)
                : HealthCheckResult.Unhealthy("The sanctions index is behind the table: customer screening waits.", data: data);
        }
        catch (SearchUnavailableException exception)
        {
            return HealthCheckResult.Unhealthy("The sanctions index cannot be reached: customer screening waits.", exception);
        }
    }
}
