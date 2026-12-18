using KYC.Write.Infrastructure.EventSourcing;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace KYC.Hosting.Health;

/// <summary>Readiness check: the event store (EventStoreDB / KurrentDB) answers a read of the end of <c>$all</c>.</summary>
internal sealed class EventStoreHealthCheck(IEventStreamStore store) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // One event at most; WaitAsync so the check's timeout holds even if the client does not observe the token.
            await store.ReadEndPositionAsync(cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
            return HealthCheckResult.Healthy();
        }
        catch (Exception ex)
        {
            return new HealthCheckResult(context.Registration.FailureStatus, "The event store is not reachable.", ex);
        }
    }
}
