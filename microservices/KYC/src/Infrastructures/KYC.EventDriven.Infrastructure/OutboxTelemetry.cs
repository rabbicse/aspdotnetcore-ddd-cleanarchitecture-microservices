using System.Diagnostics;
using System.Diagnostics.Metrics;
using KYC.Application.Abstractions;

namespace KYC.EventDriven.Infrastructure;

/// <summary>
/// The outbox relay's spans and metrics, on KYC's <see cref="KycDiagnostics.ActivitySourceName"/> source and
/// <see cref="KycDiagnostics.MeterName"/> meter. Plain <c>System.Diagnostics</c>: nothing is collected unless a
/// listener (the OpenTelemetry SDK, or a test) subscribes.
/// </summary>
public sealed class OutboxTelemetry : IDisposable
{
    // Attribute names: OpenTelemetry messaging semantic conventions, plus KYC's own under "kyc.".
    public const string MessagingSystem = "messaging.system";
    public const string MessagingOperationType = "messaging.operation.type";
    public const string MessagingOperationName = "messaging.operation.name";
    public const string MessagingDestinationName = "messaging.destination.name";
    public const string MessagingMessageId = "messaging.message.id";
    public const string ErrorType = "error.type";
    public const string EventName = "kyc.event.name";
    public const string Attempt = "kyc.outbox.attempt";

    private readonly Meter? _ownedMeter;
    private BacklogSample? _sample;

    public OutboxTelemetry(IMeterFactory? meterFactory = null)
    {
        var meter = meterFactory?.Create(KycDiagnostics.MeterName) ?? (_ownedMeter = new Meter(KycDiagnostics.MeterName));

        Published = meter.CreateCounter<long>(
            "kyc.outbox.published", unit: "{message}", description: "Outbox messages the broker accepted.");
        PublishFailures = meter.CreateCounter<long>(
            "kyc.outbox.publish.failures", unit: "{message}", description: "Failed attempts to publish an outbox message.");
        PublishDuration = meter.CreateHistogram<double>(
            "kyc.outbox.publish.duration", unit: "s", description: "Time to publish one outbox message, until the broker acknowledged or refused it.");

        PendingGauge = meter.CreateObservableGauge(
            "kyc.outbox.pending", ObservePending, unit: "{message}", description: "Outbox messages waiting to be published.");
        DeadLetteredGauge = meter.CreateObservableGauge(
            "kyc.outbox.dead_lettered", ObserveDeadLettered, unit: "{message}", description: "Outbox messages given up on; they need an operator.");
        OldestPendingAgeGauge = meter.CreateObservableGauge(
            "kyc.outbox.oldest_pending.age", ObserveOldestPendingAge, unit: "s", description: "Age of the oldest message waiting to be published.");
    }

    public Counter<long> Published { get; }

    public Counter<long> PublishFailures { get; }

    public Histogram<double> PublishDuration { get; }

    public ObservableGauge<long> PendingGauge { get; }

    public ObservableGauge<long> DeadLetteredGauge { get; }

    public ObservableGauge<double> OldestPendingAgeGauge { get; }

    /// <summary>Whether anything collects the backlog gauges, so measuring the backlog (a database query) is worth it.</summary>
    public bool BacklogObserved => PendingGauge.Enabled || DeadLetteredGauge.Enabled || OldestPendingAgeGauge.Enabled;

    /// <summary>When the backlog was last measured, or null if never.</summary>
    public DateTime? BacklogSampledAtUtc => Volatile.Read(ref _sample)?.SampledAtUtc;

    /// <summary>Stores the latest backlog measurement, which the gauges report until the next one.</summary>
    public void RecordBacklog(OutboxBacklog? backlog, DateTime sampledAtUtc) =>
        Volatile.Write(ref _sample, new BacklogSample(backlog, sampledAtUtc));

    /// <summary>
    /// Starts the producer span of one publish attempt, as a child of the trace that staged the message when it carries
    /// one, so the request and its delivery read as one trace. Null when nobody samples it.
    /// </summary>
    public static Activity? StartPublishActivity(OutboxMessage message, string? messagingSystem, string? destination)
    {
        ArgumentNullException.ThrowIfNull(message);

        ActivityContext.TryParse(message.TraceParent, message.TraceState, isRemote: true, out var parent);

        var activity = KycDiagnostics.ActivitySource.StartActivity(
            destination is null ? "publish" : $"publish {destination}", ActivityKind.Producer, parent);
        if (activity is { IsAllDataRequested: true })
        {
            activity.SetTag(MessagingSystem, messagingSystem);
            activity.SetTag(MessagingOperationType, "send");
            activity.SetTag(MessagingOperationName, "publish");
            activity.SetTag(MessagingDestinationName, destination);
            activity.SetTag(MessagingMessageId, message.Id.ToString("D"));
            activity.SetTag(EventName, message.Name);
            activity.SetTag(Attempt, message.Attempts + 1);
        }

        return activity;
    }

    /// <summary>Records a successful publish on the metrics.</summary>
    public void RecordPublished(OutboxMessage message, string? destination, TimeSpan elapsed)
    {
        var tags = Tags(message, destination);
        Published.Add(1, tags);
        PublishDuration.Record(elapsed.TotalSeconds, tags);
    }

    /// <summary>Records a failed publish on the span and the metrics. The exception's message never carries event data.</summary>
    public void RecordFailed(Activity? activity, OutboxMessage message, string? destination, TimeSpan elapsed, Exception exception)
    {
        var errorType = exception.GetType().FullName ?? exception.GetType().Name;

        activity?.SetStatus(ActivityStatusCode.Error, exception.Message);
        activity?.SetTag(ErrorType, errorType);
        activity?.AddException(exception);

        var tags = Tags(message, destination);
        tags.Add(ErrorType, errorType);
        PublishFailures.Add(1, tags);
        PublishDuration.Record(elapsed.TotalSeconds, tags);
    }

    public void Dispose() => _ownedMeter?.Dispose();

    private static TagList Tags(OutboxMessage message, string? destination) =>
        new() { { EventName, message.Name }, { MessagingDestinationName, destination } };

    private IEnumerable<Measurement<long>> ObservePending() =>
        Volatile.Read(ref _sample)?.Backlog is { } backlog ? [new Measurement<long>(backlog.Pending)] : [];

    private IEnumerable<Measurement<long>> ObserveDeadLettered() =>
        Volatile.Read(ref _sample)?.Backlog is { } backlog ? [new Measurement<long>(backlog.DeadLettered)] : [];

    private IEnumerable<Measurement<double>> ObserveOldestPendingAge()
    {
        if (Volatile.Read(ref _sample) is not { Backlog: { } backlog } sample)
        {
            return [];
        }

        // Age as of the measurement: 0 when nothing is pending.
        var age = backlog.OldestPendingOccurredOnUtc is { } oldest
            ? Math.Max(0, (sample.SampledAtUtc - oldest).TotalSeconds)
            : 0;
        return [new Measurement<double>(age)];
    }

    private sealed record BacklogSample(OutboxBacklog? Backlog, DateTime SampledAtUtc);
}
