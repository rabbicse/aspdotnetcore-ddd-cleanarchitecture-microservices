using System.Text;
using Confluent.Kafka;
using KYC.EventDriven.Infrastructure;
using KYC.EventDriven.Infrastructure.Kafka;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace KYC.Infrastructure.UnitTests.EventDriven;

public class KafkaMessagePublisherTests
{
    [Fact]
    public async Task Publishes_the_payload_keyed_by_partition_key_with_the_envelope_in_headers()
    {
        var producer = Substitute.For<IProducer<string, string>>();
        Message<string, string>? sent = null;
        string? topic = null;
        producer.ProduceAsync(Arg.Do<string>(t => topic = t), Arg.Do<Message<string, string>>(m => sent = m), Arg.Any<CancellationToken>())
            .Returns(new DeliveryResult<string, string>());
        var publisher = new KafkaMessagePublisher(producer, Options.Create(new KafkaOptions { PublishTopic = "kyc.customers" }));
        var registry = new IntegrationEventRegistry().Register<ThingHappened>();
        var thingId = Guid.NewGuid();
        var message = OutboxMessage.From(new ThingHappened(thingId, "x"), registry);

        await publisher.PublishAsync(message, default);

        Assert.Equal("kyc.customers", topic);
        Assert.Equal(thingId.ToString("D"), sent!.Key);
        Assert.Equal(message.Payload, sent.Value);
        Assert.Equal("test.thing-happened.v1", Encoding.UTF8.GetString(sent.Headers.GetLastBytes(KafkaHeaders.EventName)));
        Assert.Equal(message.Id.ToString("D"), Encoding.UTF8.GetString(sent.Headers.GetLastBytes(KafkaHeaders.EventId)));
    }

    [Fact]
    public async Task A_broker_rejection_propagates_so_the_relay_retries()
    {
        var producer = Substitute.For<IProducer<string, string>>();
        producer.ProduceAsync(Arg.Any<string>(), Arg.Any<Message<string, string>>(), Arg.Any<CancellationToken>())
            .Returns<DeliveryResult<string, string>>(_ => throw new ProduceException<string, string>(
                new Error(ErrorCode.BrokerNotAvailable), new DeliveryResult<string, string>()));
        var publisher = new KafkaMessagePublisher(producer, Options.Create(new KafkaOptions()));
        var message = OutboxMessage.From(new ThingHappened(Guid.NewGuid(), "x"), new IntegrationEventRegistry().Register<ThingHappened>());

        await Assert.ThrowsAsync<ProduceException<string, string>>(() => publisher.PublishAsync(message, default));
    }
}

public class KycIntegrationEventRegistrationTests
{
    [Fact]
    public void Every_KYC_integration_event_is_registered_under_its_wire_name()
    {
        var registry = new IntegrationEventRegistry()
            .RegisterFromAssembly(typeof(KYC.Application.Abstractions.IntegrationEvent).Assembly);

        Assert.Equal(
            ["kyc.customer-created.v1", "kyc.customer-deleted.v1", "kyc.customer-rejected.v1", "kyc.customer-updated.v1", "kyc.customer-verified.v1"],
            registry.Names.Order().ToArray());
    }
}
