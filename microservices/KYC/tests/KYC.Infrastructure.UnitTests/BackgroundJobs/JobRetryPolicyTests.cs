using System.Text.Json;
using KYC.Application.Abstractions.Jobs;
using KYC.BackgroundJobs.Infrastructure;
using KYC.BackgroundJobs.Infrastructure.Persistence;

namespace KYC.Infrastructure.UnitTests.BackgroundJobs;

public class JobRetryPolicyTests
{
    private static readonly TimeSpan Initial = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Max = TimeSpan.FromMinutes(5);

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(3, 8)]
    [InlineData(5, 32)]
    public void The_delay_doubles_each_attempt(int attempt, int fullSeconds)
    {
        // jitter 0 gives the fixed half, jitter close to 1 almost the full exponential delay.
        Assert.Equal(TimeSpan.FromSeconds(fullSeconds / 2.0), JobRetryPolicy.Backoff(attempt, Initial, Max, 0));
        Assert.Equal(fullSeconds, JobRetryPolicy.Backoff(attempt, Initial, Max, 0.999999).TotalSeconds, precision: 3);
    }

    [Fact]
    public void The_delay_is_capped()
    {
        var delay = JobRetryPolicy.Backoff(40, Initial, Max, 0.999999);

        Assert.True(delay <= Max);
        Assert.True(delay >= Max / 2);
    }

    [Fact]
    public void Jitter_spreads_retries_between_half_and_the_full_delay()
    {
        var random = new Random(42);
        var delays = Enumerable.Range(0, 200)
            .Select(_ => JobRetryPolicy.Backoff(4, Initial, Max, random.NextDouble()))
            .ToList();

        Assert.All(delays, delay => Assert.InRange(delay, TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(16)));
        Assert.True(delays.Distinct().Count() > 100, "jittered delays should differ");
    }

    [Theory]
    [InlineData(0, 0.5)]
    [InlineData(1, -0.1)]
    [InlineData(1, 1.0)]
    public void Out_of_range_arguments_are_rejected(int attempt, double jitter) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => JobRetryPolicy.Backoff(attempt, Initial, Max, jitter));

    [Fact]
    public void An_unreadable_payload_is_permanent()
    {
        var result = JobRetryPolicy.Classify(new JobPayloadException("The stored payload is not a valid Thing."));

        Assert.Equal(JobOutcome.PermanentFailure, result.Outcome);
    }

    [Fact]
    public void Other_exceptions_are_retried_and_their_message_is_not_stored()
    {
        // Exception messages can carry personal data (a SQL error quoting a value); only the type is stored.
        var result = JobRetryPolicy.Classify(new InvalidOperationException("Duplicate key value (Ada Lovelace)"));

        Assert.Equal(JobOutcome.RetryableFailure, result.Outcome);
        Assert.DoesNotContain("Ada", result.Error, StringComparison.Ordinal);
        Assert.Contains(nameof(InvalidOperationException), result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Long_errors_are_truncated_to_the_column_size()
    {
        var error = JobRetryPolicy.Truncate(new string('x', 5000));

        Assert.Equal(JobLimits.ErrorMaxLength, error.Length);
    }
}

public class JobTypeRegistryTests
{
    [JobKind("tests.first.v1")]
    private sealed record First(string Value);

    [JobKind("tests.first.v1")]
    private sealed record SameKind(string Value);

    private sealed class FirstHandler : IJobHandler<First>
    {
        public Task<JobResult> HandleAsync(First payload, JobContext context, CancellationToken cancellationToken) =>
            Task.FromResult(JobResult.Succeeded());
    }

    private sealed class SameKindHandler : IJobHandler<SameKind>
    {
        public Task<JobResult> HandleAsync(SameKind payload, JobContext context, CancellationToken cancellationToken) =>
            Task.FromResult(JobResult.Succeeded());
    }

    private static IEnumerable<JobHandlerDescriptor> Descriptors(Action<Microsoft.Extensions.DependencyInjection.IServiceCollection> register)
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        register(services);
        return services.Where(s => s.ServiceType == typeof(JobHandlerDescriptor))
            .Select(s => (JobHandlerDescriptor)s.ImplementationInstance!);
    }

    [Fact]
    public void Kinds_resolve_by_name_and_by_payload_type()
    {
        var registry = new JobTypeRegistry(Descriptors(s => s.AddJobHandler<First, FirstHandler>()));

        Assert.True(registry.TryGetByKind("tests.first.v1", out var byKind));
        Assert.Equal(typeof(First), byKind.PayloadType);
        Assert.Equal("tests.first.v1", registry.GetByPayloadType(typeof(First)).Kind);
    }

    [Fact]
    public void Two_payload_types_cannot_share_a_kind()
    {
        Assert.Throws<InvalidOperationException>(() => new JobTypeRegistry(Descriptors(s =>
        {
            s.AddJobHandler<First, FirstHandler>();
            s.AddJobHandler<SameKind, SameKindHandler>();
        })));
    }

    [Fact]
    public void Unknown_names_and_types_are_not_resolved()
    {
        var registry = new JobTypeRegistry(Descriptors(s => s.AddJobHandler<First, FirstHandler>()));

        Assert.False(registry.TryGetByKind("System.Diagnostics.Process, System", out _));
        Assert.Throws<InvalidOperationException>(() => registry.GetByPayloadType(typeof(string)));
    }

    [Fact]
    public void Payloads_are_stored_without_type_metadata()
    {
        var json = JsonSerializer.Serialize(new First("x"), JobTypeRegistry.SerializerOptions);

        Assert.Equal("""{"value":"x"}""", json);
    }
}
