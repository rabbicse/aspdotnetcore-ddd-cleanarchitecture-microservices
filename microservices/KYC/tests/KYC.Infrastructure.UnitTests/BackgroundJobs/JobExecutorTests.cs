using System.Text.Json;
using KYC.Application.Abstractions.Jobs;
using KYC.BackgroundJobs.Infrastructure;
using KYC.BackgroundJobs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KYC.Infrastructure.UnitTests.BackgroundJobs;

[JobKind("tests.scripted.v1")]
public sealed record ScriptedJob(string Behaviour);

public sealed record ScriptedResult(string Echo);

/// <summary>Does what the payload says: succeed, fail permanently, fail retryably, throw, or wait to be cancelled.</summary>
public sealed class ScriptedJobHandler : IJobHandler<ScriptedJob>
{
    public async Task<JobResult> HandleAsync(ScriptedJob payload, JobContext context, CancellationToken cancellationToken)
    {
        switch (payload.Behaviour)
        {
            case "succeed":
                return JobResult.Succeeded(new ScriptedResult("done"));
            case "permanent":
                return JobResult.Permanent("Bad input.");
            case "retry":
                return JobResult.Retry("Try later.");
            case "hang":
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return JobResult.Succeeded();
            default:
                throw new InvalidOperationException("Something private went wrong.");
        }
    }
}

/// <summary>Records what the executor asked the store to do.</summary>
internal sealed class RecordingJobStore : IJobStore
{
    public List<string> Calls { get; } = [];

    public string? CompletedResult { get; private set; }

    public (string Error, TimeSpan? RetryAfter)? Failure { get; private set; }

    public Task<(Guid Id, EnqueueOutcome Outcome)> EnqueueAsync(NewJob job, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<int> ExpireIdempotencyKeysAsync(TimeSpan lifetime, CancellationToken cancellationToken) =>
        Task.FromResult(0);

    public Task<JobRecord?> GetAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<JobRecord>> ClaimAsync(string workerId, int maxJobs, TimeSpan lease, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<JobRecord>>([]);

    public Task<bool> RenewLeaseAsync(Guid id, string workerId, int attempt, TimeSpan lease, CancellationToken cancellationToken)
    {
        Calls.Add("renew");
        return Task.FromResult(true);
    }

    public Task<bool> CompleteAsync(Guid id, string workerId, int attempt, string? resultJson, CancellationToken cancellationToken)
    {
        Calls.Add("complete");
        CompletedResult = resultJson;
        return Task.FromResult(true);
    }

    public Task<string?> FailAsync(Guid id, string workerId, int attempt, string error, TimeSpan? retryAfter, CancellationToken cancellationToken)
    {
        Calls.Add("fail");
        Failure = (error, retryAfter);
        return Task.FromResult<string?>(retryAfter is null ? "Failed" : "Queued");
    }

    public Task<bool> ReleaseAsync(Guid id, string workerId, int attempt, CancellationToken cancellationToken)
    {
        Calls.Add("release");
        return Task.FromResult(true);
    }

    public Task<int> RecoverExpiredLeasesAsync(CancellationToken cancellationToken) => Task.FromResult(0);

    public Task<int> PurgeFinishedAsync(TimeSpan retention, CancellationToken cancellationToken) => Task.FromResult(0);
}

public class JobExecutorTests
{
    private readonly RecordingJobStore _store = new();
    private readonly BackgroundJobOptions _options = new()
    {
        InitialBackoff = TimeSpan.FromSeconds(10),
        MaxBackoff = TimeSpan.FromMinutes(1),
        LeaseDuration = TimeSpan.FromMinutes(1),
    };

    private JobExecutor CreateExecutor()
    {
        var services = new ServiceCollection().AddJobHandler<ScriptedJob, ScriptedJobHandler>();
        var provider = services.BuildServiceProvider();
        var registry = new JobTypeRegistry(provider.GetServices<JobHandlerDescriptor>());
        return new JobExecutor(
            provider.GetRequiredService<IServiceScopeFactory>(), _store, registry, Options.Create(_options),
            NullLogger<JobExecutor>.Instance);
    }

    private static JobRecord Job(string behaviour, string kind = "tests.scripted.v1", int attempt = 1) => new()
    {
        Id = Guid.CreateVersion7(),
        Kind = kind,
        Payload = JsonSerializer.Serialize(new ScriptedJob(behaviour), JobTypeRegistry.SerializerOptions),
        Status = JobStatus.Running,
        Attempts = attempt,
        MaxAttempts = 5,
    };

    [Fact]
    public async Task A_successful_job_is_completed_with_its_result_as_json()
    {
        await CreateExecutor().RunAsync(Job("succeed"), "worker-1", CancellationToken.None);

        Assert.Equal(["complete"], _store.Calls);
        Assert.Equal("""{"echo":"done"}""", _store.CompletedResult);
    }

    [Fact]
    public async Task A_permanent_failure_is_not_retried()
    {
        await CreateExecutor().RunAsync(Job("permanent"), "worker-1", CancellationToken.None);

        Assert.Equal(["fail"], _store.Calls);
        Assert.Equal("Bad input.", _store.Failure!.Value.Error);
        Assert.Null(_store.Failure.Value.RetryAfter);
    }

    [Fact]
    public async Task A_retryable_failure_is_retried_after_a_backoff_for_its_attempt()
    {
        await CreateExecutor().RunAsync(Job("retry", attempt: 2), "worker-1", CancellationToken.None);

        var retryAfter = _store.Failure!.Value.RetryAfter;
        Assert.NotNull(retryAfter);
        // attempt 2: 10s * 2 = 20s, jittered into [10s, 20s]
        Assert.InRange(retryAfter.Value, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task An_exception_is_retried_without_storing_its_message()
    {
        await CreateExecutor().RunAsync(Job("throw"), "worker-1", CancellationToken.None);

        Assert.NotNull(_store.Failure!.Value.RetryAfter);
        Assert.DoesNotContain("private", _store.Failure.Value.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_kind_fails_permanently()
    {
        await CreateExecutor().RunAsync(Job("succeed", kind: "tests.removed.v1"), "worker-1", CancellationToken.None);

        Assert.Null(_store.Failure!.Value.RetryAfter);
        Assert.Contains("tests.removed.v1", _store.Failure.Value.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unreadable_payload_fails_permanently()
    {
        var job = Job("succeed");
        job.Payload = """{"behaviour": 42}""";

        await CreateExecutor().RunAsync(job, "worker-1", CancellationToken.None);

        Assert.Null(_store.Failure!.Value.RetryAfter);
    }

    [Fact]
    public async Task A_job_cancelled_at_shutdown_is_handed_back_without_counting_as_a_failure()
    {
        using var abort = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await CreateExecutor().RunAsync(Job("hang"), "worker-1", abort.Token);

        Assert.Equal(["release"], _store.Calls);
    }
}

public class JobsModelTests
{
    [Fact]
    public void The_job_store_migrations_are_up_to_date_with_the_model()
    {
        using var context = new JobsDbContext(new DbContextOptionsBuilder<JobsDbContext>()
            .UseNpgsql("Host=unused;Database=unused")
            .Options);

        Assert.False(
            context.Database.HasPendingModelChanges(),
            "The jobs EF model differs from its migration snapshot. Add a migration: " +
            "dotnet ef migrations add <Name> --project src/Infrastructures/KYC.BackgroundJobs.Infrastructure --output-dir Persistence/Migrations");
    }
}

public class BackgroundJobsDependencyInjectionTests
{
    private static IConfiguration Config(params (string Key, string Value)[] settings) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(setting => setting.Key, setting => (string?)setting.Value))
            .Build();

    [Fact]
    public void The_job_store_requires_a_connection_string()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => new ServiceCollection().AddBackgroundJobsInfrastructureServices(Config()));

        Assert.Contains("JobsConnection", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_scheduler_status_reader_and_worker_are_registered()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddBackgroundJobsInfrastructureServices(Config(
            ("ConnectionStrings:JobsConnection", "Host=unused;Database=unused"),
            ("BackgroundJobs:Concurrency", "8")));

        using var provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<IJobScheduler>());
        Assert.NotNull(provider.GetRequiredService<IJobStatusReader>());
        Assert.Contains(provider.GetServices<IHostedService>(), service => service is JobWorker);
        Assert.Equal(8, provider.GetRequiredService<IOptions<BackgroundJobOptions>>().Value.Concurrency);
    }

    [Fact]
    public void Non_positive_intervals_are_rejected()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddBackgroundJobsInfrastructureServices(Config(
            ("ConnectionStrings:JobsConnection", "Host=unused;Database=unused"),
            ("BackgroundJobs:PollInterval", "00:00:00")));

        using var provider = services.BuildServiceProvider();

        var error = Assert.Throws<InvalidOperationException>(
            () => provider.GetRequiredService<IOptions<BackgroundJobOptions>>().Value);
        Assert.Contains("PollInterval", error.Message, StringComparison.Ordinal);
    }
}
