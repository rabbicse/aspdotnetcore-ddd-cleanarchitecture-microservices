using System.Diagnostics;
using System.Text;
using Confluent.Kafka;
using KYC.EventDriven.Infrastructure;
using KYC.EventDriven.Infrastructure.Kafka;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace KYC.Infrastructure.UnitTests.EventDriven;

/// <summary>The W3C trace context travels from the request that staged an event, through the outbox, to Kafka.</summary>
public class TraceContextPropagationTests
{
    private static readonly IntegrationEventRegistry Registry = new IntegrationEventRegistry().Register<ThingHappened>();

    private static Activity StartRequestActivity(string traceState = "vendor=value")
    {
        var activity = new Activity("POST /api/customers").SetIdFormat(ActivityIdFormat.W3C);
        activity.ActivityTraceFlags = ActivityTraceFlags.Recorded;
        activity.TraceStateString = traceState;
        return activity.Start();
    }

    private static (IProducer<string, string> Producer, Func<Message<string, string>?> Sent) Producer()
    {
        var producer = Substitute.For<IProducer<string, string>>();
        Message<string, string>? sent = null;
        producer.ProduceAsync(Arg.Any<string>(), Arg.Do<Message<string, string>>(m => sent = m), Arg.Any<CancellationToken>())
            .Returns(new DeliveryResult<string, string>());
        return (producer, () => sent);
    }

    private static string? Header(Message<string, string> message, string key) =>
        message.Headers.TryGetLastBytes(key, out var bytes) ? Encoding.UTF8.GetString(bytes) : null;

    [Fact]
    public void Staging_an_event_captures_the_current_trace_context()
    {
        using var request = StartRequestActivity();

        var message = OutboxMessage.From(new ThingHappened(Guid.NewGuid(), "x"), Registry);

        Assert.Equal($"00-{request.TraceId}-{request.SpanId}-01", message.TraceParent);
        Assert.Equal(request.Id, message.TraceParent);
        Assert.Equal("vendor=value", message.TraceState);
    }

    [Fact]
    public void Staging_an_event_outside_any_trace_leaves_the_context_empty()
    {
        Assert.Null(Activity.Current);

        var message = OutboxMessage.From(new ThingHappened(Guid.NewGuid(), "x"), Registry);

        Assert.Null(message.TraceParent);
        Assert.Null(message.TraceState);
    }

    [Fact]
    public void An_oversized_tracestate_is_not_stored()
    {
        using var request = StartRequestActivity(traceState: "k=" + new string('v', OutboxMessage.MaxTraceStateLength));

        var message = OutboxMessage.From(new ThingHappened(Guid.NewGuid(), "x"), Registry);

        Assert.NotNull(message.TraceParent);
        Assert.Null(message.TraceState);
    }

    [Fact]
    public async Task The_publisher_writes_the_stored_trace_context_to_the_kafka_headers()
    {
        OutboxMessage message;
        using (StartRequestActivity())
        {
            message = OutboxMessage.From(new ThingHappened(Guid.NewGuid(), "x"), Registry);
        }

        // The relay runs later, outside the request: only the stored context is left.
        Assert.Null(Activity.Current);
        var (producer, sent) = Producer();

        await new KafkaMessagePublisher(producer, Options.Create(new KafkaOptions())).PublishAsync(message, default);

        Assert.Equal(message.TraceParent, Header(sent()!, KafkaHeaders.TraceParent));
        Assert.Equal("vendor=value", Header(sent()!, KafkaHeaders.TraceState));
    }

    [Fact]
    public async Task Inside_a_publish_span_the_publisher_propagates_that_span()
    {
        OutboxMessage message;
        using (StartRequestActivity())
        {
            message = OutboxMessage.From(new ThingHappened(Guid.NewGuid(), "x"), Registry);
        }

        ActivityContext.TryParse(message.TraceParent, null, isRemote: true, out var stored);
        using var publishSpan = new Activity("publish").SetParentId(stored.TraceId, stored.SpanId, stored.TraceFlags).Start();
        var (producer, sent) = Producer();

        await new KafkaMessagePublisher(producer, Options.Create(new KafkaOptions())).PublishAsync(message, default);

        // Same trace, but the consumer's parent is the producer span, not the original request.
        Assert.Equal(publishSpan.Id, Header(sent()!, KafkaHeaders.TraceParent));
        Assert.Contains(stored.TraceId.ToHexString(), Header(sent()!, KafkaHeaders.TraceParent));
    }

    [Fact]
    public async Task Without_any_trace_context_no_trace_headers_are_written()
    {
        var message = OutboxMessage.From(new ThingHappened(Guid.NewGuid(), "x"), Registry);
        var (producer, sent) = Producer();

        await new KafkaMessagePublisher(producer, Options.Create(new KafkaOptions())).PublishAsync(message, default);

        Assert.Null(Header(sent()!, KafkaHeaders.TraceParent));
        Assert.Null(Header(sent()!, KafkaHeaders.TraceState));
    }
}
