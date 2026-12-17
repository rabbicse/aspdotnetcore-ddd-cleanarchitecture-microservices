using System.Collections.Concurrent;
using System.Diagnostics;
using KYC.Application.Abstractions.Jobs;
using KYC.BackgroundJobs.Infrastructure;
using KYC.Infrastructure.IntegrationTests.Fixtures;
using Microsoft.Extensions.DependencyInjection;

namespace KYC.Infrastructure.IntegrationTests.BackgroundJobs;

/// <param name="Behaviour"><c>ok</c>, <c>slow</c>, <c>fail-twice</c>, <c>always-fail</c> or <c>invalid</c>.</param>
[JobKind("tests.probe.v1")]
public sealed record ProbeJob(string Behaviour, string Tag);

public sealed record ProbeResult(string Tag);

/// <summary>Counts how often each job ran.</summary>
public sealed class ProbeLog
{
    public ConcurrentDictionary<Guid, int> Runs { get; } = new();
}

public sealed class ProbeJobHandler(ProbeLog log) : IJobHandler<ProbeJob>
{
    public async Task<JobResult> HandleAsync(ProbeJob payload, JobContext context, CancellationToken cancellationToken)
    {
        log.Runs.AddOrUpdate(context.JobId.Value, 1, (_, runs) => runs + 1);

        switch (payload.Behaviour)
        {
            case "slow":
                await Task.Delay(TimeSpan.FromMilliseconds(400), cancellationToken);
                break;
            case "fail-twice" when context.Attempt <= 2:
                throw new TimeoutException("The downstream service timed out.");
            case "always-fail":
                return JobResult.Retry("Still failing.");
            case "invalid":
                return JobResult.Permanent("The input can never be processed.");
        }

        return JobResult.Succeeded(new ProbeResult(payload.Tag));
    }
}

[Trait("Category", "Integration")]
public sealed class PostgresJobQueueTests(JobsPostgresFixture postgres) : IClassFixture<JobsPostgresFixture>, IAsyncLifetime
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    private readonly List<ServiceProvider> _providers = [];
    private readonly List<JobWorker> _workers = [];

    // Tests in a class run one after another; each starts from an empty table.
    public Task InitializeAsync() => postgres.ScalarAsync<object>("DELETE FROM jobs.jobs");

    public async Task DisposeAsync()
    {
        foreach (var worker in _workers)
        {
            await worker.StopAsync(CancellationToken.None);
            worker.Dispose();
        }

        foreach (var provider in _providers)
        {
            await provider.DisposeAsync();
        }
    }

    private ServiceProvider Services(params (string Key, string Value)[] settings)
    {
        var services = postgres.BuildServices(settings);
        services.AddSingleton<ProbeLog>();
        services.AddJobHandler<ProbeJob, ProbeJobHandler>();
        var provider = services.BuildServiceProvider();
        _providers.Add(provider);
        return provider;
    }

    private async Task<JobWorker> StartWorkerAsync(IServiceProvider provider)
    {
        var worker = ActivatorUtilities.CreateInstance<JobWorker>(provider);
        _workers.Add(worker);
        await worker.StartAsync(CancellationToken.None);
        await worker.Listening.WaitAsync(Patience);
        return worker;
    }

    private static async Task<JobSnapshot> WaitForAsync(
        IServiceProvider provider, JobId id, Func<JobSnapshot, bool> condition, TimeSpan? timeout = null)
    {
        var reader = provider.GetRequiredService<IJobStatusReader>();
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            var job = await reader.GetAsync(id);
            if (job is not null && condition(job))
            {
                return job;
            }

            if (deadline.Elapsed > (timeout ?? Patience))
            {
                Assert.Fail($"Job {id} did not reach the expected state in time. Last seen: {job}");
            }

            await Task.Delay(25);
        }
    }

    [Fact]
    public async Task A_queued_job_is_executed_and_its_result_stored()
    {
        var provider = Services();
        await StartWorkerAsync(provider);

        var id = (await provider.GetRequiredService<IJobScheduler>().EnqueueAsync(new ProbeJob("ok", "first"))).Id;

        var job = await WaitForAsync(provider, id, job => job.Status == JobStatus.Succeeded);
        Assert.Equal("tests.probe.v1", job.Kind);
        Assert.Equal(1, job.Attempts);
        Assert.NotNull(job.StartedAt);
        Assert.NotNull(job.FinishedAt);
        Assert.Null(job.Error);
        Assert.Equal("first", job.Result!.Value.GetProperty("tag").GetString());

        // The payload is plain JSON (no type metadata) and is cleared once the job succeeded.
        Assert.Equal("{}", await postgres.ScalarAsync<string>(
            "SELECT payload::text FROM jobs.jobs WHERE id = @id", ("id", id.Value)));
    }

    [Fact]
    public async Task The_payload_is_stored_as_plain_json_without_type_names()
    {
        var provider = Services();

        var id = (await provider.GetRequiredService<IJobScheduler>().EnqueueAsync(new ProbeJob("ok", "plain"))).Id;

        var payload = await postgres.ScalarAsync<string>("SELECT payload::text FROM jobs.jobs WHERE id = @id", ("id", id.Value));
        Assert.Equal("""{"tag": "plain", "behaviour": "ok"}""", payload);
        Assert.DoesNotContain("$type", payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_same_idempotency_key_returns_the_existing_job()
    {
        var provider = Services();
        var scheduler = provider.GetRequiredService<IJobScheduler>();

        var first = await scheduler.EnqueueAsync(new ProbeJob("ok", "a"), "order-42");
        var concurrent = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(_ => scheduler.EnqueueAsync(new ProbeJob("ok", "a"), "order-42")));
        var other = await scheduler.EnqueueAsync(new ProbeJob("ok", "c"), "order-43");

        Assert.Equal(JobEnqueueOutcome.Created, first.Outcome);
        Assert.All(concurrent, result => Assert.Equal((first.Id, JobEnqueueOutcome.Existing), (result.Id, result.Outcome)));
        Assert.NotEqual(first.Id, other.Id);
        Assert.Equal(2L, await postgres.ScalarAsync<long>("SELECT count(*) FROM jobs.jobs"));
    }

    [Fact]
    public async Task The_same_idempotency_key_with_another_payload_is_refused_and_queues_nothing()
    {
        var provider = Services();
        var scheduler = provider.GetRequiredService<IJobScheduler>();

        var first = await scheduler.EnqueueAsync(new ProbeJob("ok", "a"), "order-44");
        var different = await scheduler.EnqueueAsync(new ProbeJob("ok", "b"), "order-44");

        Assert.Equal(JobEnqueueOutcome.KeyReused, different.Outcome);
        Assert.Equal(first.Id, different.Id);
        Assert.Equal(1L, await postgres.ScalarAsync<long>("SELECT count(*) FROM jobs.jobs"));
    }

    [Fact]
    public async Task An_idempotency_key_past_its_lifetime_is_cleared_and_may_queue_a_new_job()
    {
        var provider = Services();
        var scheduler = provider.GetRequiredService<IJobScheduler>();
        var store = provider.GetRequiredService<IJobStore>();

        var first = await scheduler.EnqueueAsync(new ProbeJob("ok", "a"), "order-45");
        await postgres.ScalarAsync<int>(
            "WITH u AS (UPDATE jobs.jobs SET created_at = now() - interval '25 hours' WHERE id = @id RETURNING 1) SELECT count(*)::int FROM u",
            ("id", first.Id.Value));

        Assert.Equal(1, await store.ExpireIdempotencyKeysAsync(TimeSpan.FromHours(24), CancellationToken.None));
        var again = await scheduler.EnqueueAsync(new ProbeJob("ok", "b"), "order-45");

        Assert.Equal(JobEnqueueOutcome.Created, again.Outcome);
        Assert.NotEqual(first.Id, again.Id);
        Assert.NotNull(await provider.GetRequiredService<IJobStatusReader>().GetAsync(first.Id));
    }

    [Fact]
    public async Task A_job_remembers_its_owner_and_idempotency_keys_are_per_owner()
    {
        var provider = Services();
        var scheduler = provider.GetRequiredService<IJobScheduler>();
        var reader = provider.GetRequiredService<IJobStatusReader>();

        var ada = (await scheduler.EnqueueAsync(new ProbeJob("ok", "ada"), "signup-1", owner: "user-ada")).Id;
        var adaAgain = (await scheduler.EnqueueAsync(new ProbeJob("ok", "ada"), "signup-1", owner: "user-ada")).Id;
        var grace = (await scheduler.EnqueueAsync(new ProbeJob("ok", "grace"), "signup-1", owner: "user-grace")).Id;
        var nobody = (await scheduler.EnqueueAsync(new ProbeJob("ok", "nobody"), "signup-1")).Id;
        var nobodyAgain = (await scheduler.EnqueueAsync(new ProbeJob("ok", "nobody"), "signup-1")).Id;

        Assert.Equal(ada, adaAgain);
        Assert.Equal(nobody, nobodyAgain);
        Assert.Equal(3, new[] { ada, grace, nobody }.Distinct().Count());
        Assert.Equal("user-ada", (await reader.GetAsync(ada))?.Owner);
        Assert.Equal("user-grace", (await reader.GetAsync(grace))?.Owner);
        Assert.Null((await reader.GetAsync(nobody))?.Owner);
    }

    [Fact]
    public async Task Competing_claims_never_take_the_same_job()
    {
        var provider = Services();
        var scheduler = provider.GetRequiredService<IJobScheduler>();
        var store = provider.GetRequiredService<IJobStore>();
        for (var i = 0; i < 50; i++)
        {
            await scheduler.EnqueueAsync(new ProbeJob("ok", $"job-{i}"));
        }

        // 20 claimers racing for 5 jobs each: SKIP LOCKED hands every job to exactly one of them.
        var claims = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(i => store.ClaimAsync($"claimer-{i}", 5, TimeSpan.FromMinutes(1), CancellationToken.None)));

        var claimed = claims.SelectMany(batch => batch.Select(job => job.Id)).ToList();
        Assert.Equal(50, claimed.Count);
        Assert.Equal(claimed.Count, claimed.Distinct().Count());
        Assert.All(claims, batch => Assert.True(batch.Count <= 5));
    }

    [Fact]
    public async Task Two_workers_run_every_job_exactly_once()
    {
        var settings = ("BackgroundJobs:Concurrency", "4");
        var first = Services(settings);
        var second = Services(settings);
        var scheduler = first.GetRequiredService<IJobScheduler>();

        var ids = new List<JobId>();
        for (var i = 0; i < 24; i++)
        {
            ids.Add((await scheduler.EnqueueAsync(new ProbeJob("slow", $"job-{i}"))).Id);
        }

        await Task.WhenAll(StartWorkerAsync(first), StartWorkerAsync(second));

        foreach (var id in ids)
        {
            await WaitForAsync(first, id, job => job.Status == JobStatus.Succeeded);
        }

        var runs = first.GetRequiredService<ProbeLog>().Runs.Concat(second.GetRequiredService<ProbeLog>().Runs).ToList();
        Assert.Equal(ids.Count, runs.Count);
        Assert.All(runs, run => Assert.Equal(1, run.Value));
        // Both workers took part (8 slots for 24 slow jobs).
        Assert.NotEmpty(first.GetRequiredService<ProbeLog>().Runs);
        Assert.NotEmpty(second.GetRequiredService<ProbeLog>().Runs);
    }

    [Fact]
    public async Task A_failing_job_is_retried_with_backoff_until_it_succeeds()
    {
        var provider = Services(
            ("BackgroundJobs:InitialBackoff", "00:00:00.050"),
            ("BackgroundJobs:MaxBackoff", "00:00:00.200"),
            ("BackgroundJobs:PollInterval", "00:00:00.100"));
        await StartWorkerAsync(provider);

        var id = (await provider.GetRequiredService<IJobScheduler>().EnqueueAsync(new ProbeJob("fail-twice", "retry"))).Id;

        var job = await WaitForAsync(provider, id, job => job.Status == JobStatus.Succeeded);
        Assert.Equal(3, job.Attempts);
        Assert.Equal(3, provider.GetRequiredService<ProbeLog>().Runs[id.Value]);
    }

    [Fact]
    public async Task A_job_that_keeps_failing_stops_after_its_maximum_attempts()
    {
        var provider = Services(
            ("BackgroundJobs:MaxAttempts", "3"),
            ("BackgroundJobs:InitialBackoff", "00:00:00.020"),
            ("BackgroundJobs:MaxBackoff", "00:00:00.050"),
            ("BackgroundJobs:PollInterval", "00:00:00.100"));
        await StartWorkerAsync(provider);

        var id = (await provider.GetRequiredService<IJobScheduler>().EnqueueAsync(new ProbeJob("always-fail", "doomed"))).Id;

        var job = await WaitForAsync(provider, id, job => job.Status == JobStatus.Failed);
        Assert.Equal(3, job.Attempts);
        Assert.Equal("Still failing.", job.Error);
        Assert.NotNull(job.FinishedAt);
    }

    [Fact]
    public async Task A_permanent_failure_is_not_retried()
    {
        var provider = Services(("BackgroundJobs:PollInterval", "00:00:00.100"));
        await StartWorkerAsync(provider);

        var id = (await provider.GetRequiredService<IJobScheduler>().EnqueueAsync(new ProbeJob("invalid", "bad"))).Id;

        var job = await WaitForAsync(provider, id, job => job.Status == JobStatus.Failed);
        Assert.Equal(1, job.Attempts);
        Assert.Equal("The input can never be processed.", job.Error);
        await Task.Delay(300);
        Assert.Equal(1, provider.GetRequiredService<ProbeLog>().Runs[id.Value]);
    }

    [Fact]
    public async Task A_job_whose_worker_died_is_recovered_when_its_lease_expires()
    {
        var provider = Services(("BackgroundJobs:MaintenanceInterval", "00:00:00.200"));
        var id = (await provider.GetRequiredService<IJobScheduler>().EnqueueAsync(new ProbeJob("ok", "orphan"))).Id;

        // A worker claims the job with a short lease and then "crashes" (never reports back).
        var store = provider.GetRequiredService<IJobStore>();
        var claimed = Assert.Single(await store.ClaimAsync("crashed-worker", 1, TimeSpan.FromMilliseconds(500), CancellationToken.None));
        Assert.Equal(id.Value, claimed.Id);

        await StartWorkerAsync(provider);

        var job = await WaitForAsync(provider, id, job => job.Status == JobStatus.Succeeded);
        Assert.Equal(2, job.Attempts); // the crashed attempt counts

        // The crashed worker can no longer change the job it lost.
        Assert.False(await store.CompleteAsync(id.Value, "crashed-worker", 1, null, CancellationToken.None));
    }

    [Fact]
    public async Task A_notification_wakes_an_idle_worker_long_before_the_poll_interval()
    {
        var provider = Services(("BackgroundJobs:PollInterval", "00:05:00"));
        await StartWorkerAsync(provider);
        await Task.Delay(500); // let the dispatcher go idle

        var started = Stopwatch.StartNew();
        var id = (await provider.GetRequiredService<IJobScheduler>().EnqueueAsync(new ProbeJob("ok", "wake-up"))).Id;

        await WaitForAsync(provider, id, job => job.Status == JobStatus.Succeeded, TimeSpan.FromSeconds(5));
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(5), $"took {started.Elapsed}");
    }

    [Fact]
    public async Task Stopping_a_worker_lets_the_running_job_finish()
    {
        var provider = Services();
        var worker = await StartWorkerAsync(provider);
        var id = (await provider.GetRequiredService<IJobScheduler>().EnqueueAsync(new ProbeJob("slow", "graceful"))).Id;
        await WaitForAsync(provider, id, job => job.Status == JobStatus.Running);

        await worker.StopAsync(new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);

        var job = await provider.GetRequiredService<IJobStatusReader>().GetAsync(id);
        Assert.Equal(JobStatus.Succeeded, job!.Status);
    }

    [Fact]
    public async Task A_job_cut_off_by_the_shutdown_timeout_is_handed_back_for_another_worker()
    {
        var provider = Services();
        var worker = await StartWorkerAsync(provider);
        var id = (await provider.GetRequiredService<IJobScheduler>().EnqueueAsync(new ProbeJob("slow", "cut-off"))).Id;
        await WaitForAsync(provider, id, job => job.Status == JobStatus.Running);

        // The host gives up almost at once: the job is cancelled and released, not failed.
        await worker.StopAsync(new CancellationTokenSource(TimeSpan.FromMilliseconds(10)).Token);

        var job = await WaitForAsync(provider, id, job => job.Status == JobStatus.Queued);
        Assert.Equal(0, job.Attempts);
        Assert.Null(job.Error);
    }
}
