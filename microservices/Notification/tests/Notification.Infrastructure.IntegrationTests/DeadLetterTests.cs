using System.Text;
using Confluent.Kafka;
using Mehedi.EventBus;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Notification.Application;
using Notification.Application.IntegrationEvents.Consumed;
using Notification.Domain.Notifications;
using Notification.Infrastructure.IntegrationTests.Fixtures;
using Testcontainers.Kafka;

namespace Notification.Infrastructure.IntegrationTests;

/// <summary>
/// The real Kafka consumer: with the mail server down, a message is retried with backoff and then dead-lettered to
/// <c>notification.dlq</c> with the <c>dlq-*</c> headers of docs/events.md; the notifications log keeps every attempt.
/// </summary>
[Trait("Category", "Integration")]
public sealed class DeadLetterTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private readonly KafkaContainer _kafka =
        new KafkaBuilder(Environment.GetEnvironmentVariable("NOTIFICATION_TEST_KAFKA_IMAGE") ?? "confluentinc/cp-kafka:7.5.12").Build();

    public Task InitializeAsync() => _kafka.StartAsync();

    public Task DisposeAsync() => _kafka.DisposeAsync().AsTask();

    [Fact]
    public async Task A_message_the_mail_server_keeps_refusing_goes_to_notification_dlq_after_the_last_attempt()
    {
        var groupId = $"notification-{Guid.NewGuid():N}";
        // A generic host (no web server): the consumer is a hosted service.
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "IntegrationTests" });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:NotificationConnection"] = postgres.ConnectionString,
            ["Messaging:Kafka:BootstrapServers"] = _kafka.GetBootstrapAddress(),
            ["Messaging:Consumer:Enabled"] = "true",
            ["Messaging:Consumer:GroupId"] = groupId,
            ["Messaging:Consumer:MaxAttempts"] = "3",
            ["Messaging:Consumer:InitialBackoff"] = "00:00:00.200",
            ["Messaging:Consumer:MaxBackoff"] = "00:00:01",
            ["Messaging:Consumer:CreateMissingTopics"] = "true",
            ["Smtp:Host"] = "127.0.0.1",
            ["Smtp:Port"] = WorkerServices.ClosedPort().ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Smtp:Timeout"] = "00:00:05",
        });
        builder.Services.AddApplications();
        builder.Services.AddNotificationInfrastructureServices(builder.Configuration);
        builder.Services.AddNotificationConsumers(builder.Configuration);
        using var app = builder.Build();
        await app.StartAsync();

        try
        {
            var customerId = Guid.NewGuid();
            var @event = new WalletOpenedIntegrationEvent(Guid.NewGuid(), customerId, "BDT");
            var serializer = app.Services.GetRequiredService<IEventSerializer>();
            await app.Services.GetRequiredService<IEventProducer>().PublishAsync(new OutgoingMessage(
                "wallet.events", @event.WalletId.ToString(), "wallet.opened.v1", @event.EventId, @event.OccurredOnUtc,
                serializer.Serialize(@event, @event.GetType())));

            var deadLetter = await ReadDeadLetterAsync(@event.EventId, TimeSpan.FromSeconds(90));

            Assert.Equal(@event.WalletId.ToString(), deadLetter.Message.Key);
            Assert.Equal("wallet.opened.v1", Header(deadLetter, "event-name"));
            Assert.Equal("wallet.events", Header(deadLetter, "dlq-source-topic"));
            Assert.Equal(groupId, Header(deadLetter, "dlq-consumer"));
            Assert.Equal("3", Header(deadLetter, "dlq-attempts"));
            Assert.StartsWith("wallet.events[", Header(deadLetter, "dlq-source-position"), StringComparison.Ordinal);
            Assert.False(string.IsNullOrEmpty(Header(deadLetter, "dlq-error-type")));
            Assert.Contains(customerId.ToString(), Encoding.UTF8.GetString(deadLetter.Message.Value), StringComparison.OrdinalIgnoreCase);

            await using var context = postgres.CreateContext();
            var notification = await context.Notifications.SingleAsync(n => n.SourceEventId == @event.EventId);
            Assert.Equal(NotificationStatus.Failed, notification.Status);
            Assert.Equal(3, notification.Attempts);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private async Task<ConsumeResult<string, byte[]>> ReadDeadLetterAsync(Guid eventId, TimeSpan timeout)
    {
        using var consumer = new ConsumerBuilder<string, byte[]>(new ConsumerConfig
        {
            BootstrapServers = _kafka.GetBootstrapAddress(),
            GroupId = $"dlq-reader-{Guid.NewGuid():N}",
            AutoOffsetReset = AutoOffsetReset.Earliest,
            AllowAutoCreateTopics = true,
        }).Build();
        consumer.Subscribe("notification.dlq");

        var deadline = DateTime.UtcNow + timeout;
        try
        {
            while (DateTime.UtcNow < deadline)
            {
                var result = await Task.Run(() => consumer.Consume(TimeSpan.FromSeconds(1)));
                if (result?.Message is not null && Header(result, "event-id") == eventId.ToString())
                {
                    return result;
                }
            }
        }
        finally
        {
            consumer.Close();
        }

        throw new TimeoutException($"No dead letter for event {eventId} within {timeout}.");
    }

    private static string? Header(ConsumeResult<string, byte[]> result, string name) =>
        result.Message.Headers.TryGetLastBytes(name, out var bytes) ? Encoding.UTF8.GetString(bytes) : null;
}
