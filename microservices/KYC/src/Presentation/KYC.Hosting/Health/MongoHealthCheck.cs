using KYC.Read.Mongo.Infrastructure.Persistence;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace KYC.Hosting.Health;

/// <summary>Readiness check: the MongoDB read model answers <c>ping</c>.</summary>
internal sealed class MongoHealthCheck(NoSqlDbContext database) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // The driver's server selection waits up to 30 s; WaitAsync ends the check at its own timeout instead.
            await database.PingAsync(cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
            return HealthCheckResult.Healthy();
        }
        catch (Exception ex)
        {
            return new HealthCheckResult(context.Registration.FailureStatus, "MongoDB is not reachable.", ex);
        }
    }
}
