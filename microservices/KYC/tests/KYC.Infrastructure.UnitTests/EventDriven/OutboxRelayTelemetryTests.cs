using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using KYC.Application.Abstractions;
using KYC.EventDriven.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace KYC.Infrastructure.UnitTests.EventDriven;

/// <summary>The relay's producer spans (ActivityListener) and metrics (MeterListener).</summary>
public sealed class OutboxRelayTelemetryTests : IDisposable
{
    private static readonly IntegrationEventRegistry Registry = new IntegrationEventRegistry().Register<ThingHappened>();

    private readonly ConcurrentBag<Activity> _activities = [];
    private readonly ActivityListener _activityListener;
    private readonly OutboxTelemetry _telemetry = new();
    private readonly MeterListener _meterListener = new();
    private readonly ConcurrentQueue<(string Instrument, double Value, Dictionary<string, object?> Tags)> _measurements = new();

    public OutboxRelayTelemetryTests()
    {
        _activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == KycDiagnostics.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = _activities.Add,
        };
        ActivitySource.AddActivityListener(_activityListener);

        // Only this test's instruments: other tests create their own telemetry on a meter of the same name.
        var meter = _telemetry.Published.Meter;
        _meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter == meter)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _meterListener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Record(instrument, value, tags));
        _meterListener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Record(instrument, value, tags));
        _meterListener.Start();
    }

    public void Dispose()
    {
        _activityListener.Dispose();
        _meterListener.Dispose();
        _telemetry.Dispose();
    }

    private void Record(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags) =>
        _measurements.Enqueue((instrument.Name, value, tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value)));

    private sealed class Store(List<OutboxMessage> messages) : IOutboxStore
    {
        public Task<IReadOnlyList<OutboxMessage>> ClaimBatchAsync(int batchSize, TimeSpan lease, DateTime nowUtc, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<OutboxMessage>>(messages.Where(m => m.PublishedOnUtc is null).Take(batchSize).ToList());

        public Task MarkPublishedAsync(OutboxMessage message, DateTime nowUtc, CancellationToken cancellationToken)
        {
            message.PublishedOnUtc = nowUtc;
            return Task.CompletedTask;
        }

        public Task MarkFailedAsync(OutboxMessage message, string errorMessage, DateTime nowUtc, DateTime nextAttemptUtc, int maxAttempts, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<OutboxBacklog?> GetBacklogAsync(CancellationToken cancellationToken) =>
            Task.FromResult<OutboxBacklog?>(new OutboxBacklog(
                messages.Count(m => m.PublishedOnUtc is null), 0, messages.Where(m => m.PublishedOnUtc is null).Min(m => (DateTime?)m.OccurredOnUtc)));
    }

    private (OutboxRelay Relay, IMessagePublisher Publisher) Relay(params OutboxMessage[] messages)
    {
        var publisher = Substitute.For<IMessagePublisher>();
        publisher.MessagingSystem.Returns("kafka");
        publisher.DestinationName.Returns("kyc.customers");

        var services = new ServiceCollection().AddSingleton<IOutboxStore>(new Store([.. messages])).BuildServiceProvider();
        var relay = new OutboxRelay(
            services.GetRequiredService<IServiceScopeFactory>(), publisher, Options.Create(new OutboxOptions()),
            TimeProvider.System, NullLogger<OutboxRelay>.Instance, _telemetry);
        return (relay, publisher);
    }

    private static OutboxMessage StagedInRequest(out ActivityTraceId traceId, out ActivitySpanId requestSpanId)
    {
        using var request = new Activity("POST /api/customers").SetIdFormat(ActivityIdFormat.W3C);
        request.ActivityTraceFlags = ActivityTraceFlags.Recorded;
        request.Start();
        traceId = request.TraceId;
        requestSpanId = request.SpanId;
        return OutboxMessage.From(new ThingHappened(Guid.NewGuid(), "x"), Registry);
    }

    private Activity PublishSpanOf(OutboxMessage message) =>
        Assert.Single(_activities, a => (string?)a.GetTagItem(OutboxTelemetry.MessagingMessageId) == message.Id.ToString("D"));

    [Fact]
    public async Task Each_publish_is_a_producer_span_in_the_trace_that_staged_the_message()
    {
        var message = StagedInRequest(out var traceId, out var requestSpanId);
        var (relay, _) = Relay(message);

        await relay.RelayOnceAsync(CancellationToken.None);

        var span = PublishSpanOf(message);
        Assert.Equal(ActivityKind.Producer, span.Kind);
        Assert.Equal("publish kyc.customers", span.DisplayName);
        Assert.Equal(traceId, span.TraceId);
        Assert.Equal(requestSpanId, span.ParentSpanId);
        Assert.Equal("kafka", span.GetTagItem(OutboxTelemetry.MessagingSystem));
        Assert.Equal("kyc.customers", span.GetTagItem(OutboxTelemetry.MessagingDestinationName));
        Assert.Equal("send", span.GetTagItem(OutboxTelemetry.MessagingOperationType));
        Assert.Equal("test.thing-happened.v1", span.GetTagItem(OutboxTelemetry.EventName));
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
    }

    [Fact]
    public async Task The_publisher_runs_inside_the_publish_span()
    {
        var message = StagedInRequest(out _, out _);
        var (relay, publisher) = Relay(message);
        Activity? current = null;
        publisher.PublishAsync(Arg.Any<OutboxMessage>(), Arg.Any<CancellationToken>())
            .Returns(_ => { current = Activity.Current; return Task.CompletedTask; });

        await relay.RelayOnceAsync(CancellationToken.None);

        Assert.Same(PublishSpanOf(message), current);
    }

    [Fact]
    public async Task A_message_without_trace_context_starts_a_new_trace()
    {
        var message = OutboxMessage.From(new ThingHappened(Guid.NewGuid(), "x"), Registry);
        var (relay, _) = Relay(message);

        await relay.RelayOnceAsync(CancellationToken.None);

        Assert.Equal(default, PublishSpanOf(message).ParentSpanId);
    }

    [Fact]
    public async Task A_failed_publish_marks_the_span_as_an_error_and_counts_the_failure()
    {
        var message = StagedInRequest(out _, out _);
        var (relay, publisher) = Relay(message);
        publisher.PublishAsync(Arg.Any<OutboxMessage>(), Arg.Any<CancellationToken>()).ThrowsAsync(new TimeoutException("broker down"));

        await relay.RelayOnceAsync(CancellationToken.None);

        var span = PublishSpanOf(message);
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Assert.Equal(typeof(TimeoutException).FullName, span.GetTagItem(OutboxTelemetry.ErrorType));

        var failure = Assert.Single(_measurements, m => m.Instrument == "kyc.outbox.publish.failures");
        Assert.Equal(1, failure.Value);
        Assert.Equal(typeof(TimeoutException).FullName, failure.Tags[OutboxTelemetry.ErrorType]);
        Assert.DoesNotContain(_measurements, m => m.Instrument == "kyc.outbox.published");
    }

    [Fact]
    public async Task Published_messages_are_counted_and_timed()
    {
        var (relay, _) = Relay(
            OutboxMessage.From(new ThingHappened(Guid.NewGuid(), "a"), Registry),
            OutboxMessage.From(new ThingHappened(Guid.NewGuid(), "b"), Registry));

        await relay.RelayOnceAsync(CancellationToken.None);

        var published = _measurements.Where(m => m.Instrument == "kyc.outbox.published").ToList();
        Assert.Equal(2, published.Sum(m => m.Value));
        Assert.All(published, m =>
        {
            Assert.Equal("test.thing-happened.v1", m.Tags[OutboxTelemetry.EventName]);
            Assert.Equal("kyc.customers", m.Tags[OutboxTelemetry.MessagingDestinationName]);
        });
        Assert.Equal(2, _measurements.Count(m => m.Instrument == "kyc.outbox.publish.duration" && m.Value >= 0));
    }

    [Fact]
    public async Task The_backlog_gauges_report_what_is_left_after_a_round()
    {
        var old = OutboxMessage.From(
            new ThingHappened(Guid.NewGuid(), "old") { OccurredOnUtc = DateTime.UtcNow.AddMinutes(-5) }, Registry);
        var (relay, publisher) = Relay(old);
        publisher.PublishAsync(Arg.Any<OutboxMessage>(), Arg.Any<CancellationToken>()).ThrowsAsync(new TimeoutException());

        await relay.RelayOnceAsync(CancellationToken.None);
        _meterListener.RecordObservableInstruments();

        Assert.Equal(1, _measurements.Single(m => m.Instrument == "kyc.outbox.pending").Value);
        Assert.Equal(0, _measurements.Single(m => m.Instrument == "kyc.outbox.dead_lettered").Value);
        Assert.InRange(_measurements.Single(m => m.Instrument == "kyc.outbox.oldest_pending.age").Value, 299, 400);
    }
}
