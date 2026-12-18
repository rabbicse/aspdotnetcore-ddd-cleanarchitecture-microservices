using System.Diagnostics;
using KYC.Hosting.Health;
using KYC.Read.Mongo.Infrastructure.Persistence;
using KYC.Write.Infrastructure.EventSourcing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

namespace KYC.Infrastructure.UnitTests.Health;

/// <summary>
/// The readiness checks both hosts serve on <c>/health/ready</c>: every dependency is checked, an unreachable one is
/// reported unhealthy, and no check outlives its timeout (so a dead dependency cannot hang the probe).
/// </summary>
public class ReadinessChecksTests
{
    // Nothing listens on port 1: the broker and MongoDB are unreachable.
    private static ServiceProvider Services()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Kafka"] = "127.0.0.1:1",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDistributedMemoryCache();
        services.AddSingleton<IEventStreamStore>(new InMemoryEventStreamStore());
        services.AddSingleton(provider => new NoSqlDbContext(
            "mongodb://127.0.0.1:1/?connectTimeoutMS=500",
            provider.GetRequiredService<ILogger<NoSqlDbContext>>()));
        services.AddHealthChecks().AddKycReadinessChecks(configuration);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Every_dependency_is_checked_and_an_unreachable_one_is_unhealthy_within_the_timeout()
    {
        await using var provider = Services();
        var health = provider.GetRequiredService<HealthCheckService>();

        var stopwatch = Stopwatch.StartNew();
        var report = await health.CheckHealthAsync(check => check.Tags.Contains(ReadinessChecks.ReadyTag));
        stopwatch.Stop();

        Assert.Equal(["distcache", "eventstore", "kafka", "mongodb"], report.Entries.Keys.Order());
        Assert.Equal(HealthStatus.Healthy, report.Entries["eventstore"].Status);
        Assert.Equal(HealthStatus.Healthy, report.Entries["distcache"].Status);
        Assert.Equal(HealthStatus.Unhealthy, report.Entries["kafka"].Status);
        Assert.Equal(HealthStatus.Unhealthy, report.Entries["mongodb"].Status);
        Assert.Equal(HealthStatus.Unhealthy, report.Status);
        // The checks run in parallel and each stops at its timeout.
        Assert.True(stopwatch.Elapsed < ReadinessChecks.CheckTimeout + TimeSpan.FromSeconds(3), $"took {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task Liveness_runs_no_check()
    {
        await using var provider = Services();
        var health = provider.GetRequiredService<HealthCheckService>();

        var report = await health.CheckHealthAsync(_ => false);

        Assert.Empty(report.Entries);
        Assert.Equal(HealthStatus.Healthy, report.Status);
    }
}
