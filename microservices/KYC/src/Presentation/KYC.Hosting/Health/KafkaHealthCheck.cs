using Confluent.Kafka;
using Mehedi.EventBus.Kafka;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace KYC.Hosting.Health;

/// <summary>
/// One admin client for the process (a librdkafka client owns threads and connections, so it is not built per probe);
/// created on the first check, disposed with the container.
/// </summary>
internal sealed class KafkaAdminProbe(KafkaOptions options) : IDisposable
{
    private readonly Lazy<IAdminClient> _client = new(() =>
    {
        var config = new AdminClientConfig
        {
            BootstrapServers = options.BootstrapServers,
            ClientId = string.IsNullOrWhiteSpace(options.ClientId) ? "kyc-health" : $"{options.ClientId}-health",
        };
        foreach (var setting in options.Settings)
        {
            config.Set(setting.Key, setting.Value);
        }

        return new AdminClientBuilder(config).Build();
    });

    /// <summary>The broker's metadata request; throws when no broker answers within <paramref name="timeout"/>.</summary>
    public int CountBrokers(TimeSpan timeout) => _client.Value.GetMetadata(timeout).Brokers.Count;

    public void Dispose()
    {
        if (_client.IsValueCreated)
        {
            _client.Value.Dispose();
        }
    }
}

/// <summary>Readiness check: a Kafka broker answers a metadata request.</summary>
internal sealed class KafkaHealthCheck(KafkaAdminProbe probe) : IHealthCheck
{
    /// <summary>Below the registration's timeout, so the metadata call ends on its own first.</summary>
    internal static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(3);

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // GetMetadata blocks; run it off the request thread.
            var brokers = await Task.Run(() => probe.CountBrokers(MetadataTimeout), cancellationToken)
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);
            return brokers > 0
                ? HealthCheckResult.Healthy()
                : new HealthCheckResult(context.Registration.FailureStatus, "Kafka reported no brokers.");
        }
        catch (Exception ex)
        {
            return new HealthCheckResult(context.Registration.FailureStatus, "Kafka is not reachable.", ex);
        }
    }
}
