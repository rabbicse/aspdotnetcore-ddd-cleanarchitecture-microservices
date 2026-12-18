using KYC.EventDriven.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace KYC.Hosting.Health;

/// <summary>The readiness checks both hosts share (tag <see cref="ReadyTag"/>, served on <c>/health/ready</c>).</summary>
public static class ReadinessChecks
{
    /// <summary>The tag <c>/health/ready</c> selects; <c>/health/live</c> runs no check.</summary>
    public const string ReadyTag = "ready";

    /// <summary>
    /// Each check gives up after this long and reports unhealthy, so a hung dependency cannot hold a probe open. The
    /// checks run in parallel, so <c>/health/ready</c> answers within about this long. Container probes use the cheap
    /// <c>/health/live</c> (or a TCP connect), so a slow dependency never restarts a container.
    /// </summary>
    public static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Adds the checks of the dependencies KYC cannot work without: the event store (<c>eventstore</c>), the MongoDB
    /// read model (<c>mongodb</c>), the Kafka broker (<c>kafka</c>) and the cache server (<c>distcache</c> or
    /// <c>redis</c>). The relational write database is checked by the host (<c>AddDbContextCheck</c>).
    /// </summary>
    public static IHealthChecksBuilder AddKycReadinessChecks(this IHealthChecksBuilder builder, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configuration);

        builder.Services.TryAddSingleton(_ => new KafkaAdminProbe(DependencyInjection.BindKafkaOptions(configuration)));

        return builder
            .AddCheck<EventStoreHealthCheck>("eventstore", tags: [ReadyTag], timeout: CheckTimeout)
            .AddCheck<MongoHealthCheck>("mongodb", tags: [ReadyTag], timeout: CheckTimeout)
            .AddCheck<KafkaHealthCheck>("kafka", tags: [ReadyTag], timeout: CheckTimeout)
            .AddCheck<CacheHealthCheck>(CacheRegistration.HealthCheckName(configuration), tags: [ReadyTag], timeout: CheckTimeout);
    }
}
