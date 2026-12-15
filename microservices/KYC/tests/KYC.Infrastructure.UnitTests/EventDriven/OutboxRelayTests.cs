using KYC.EventDriven.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace KYC.Infrastructure.UnitTests.EventDriven;

public class OutboxRelayTests
{
    private static readonly IntegrationEventRegistry Registry = new IntegrationEventRegistry().Register<ThingHappened>();

    private sealed class InMemoryStore(List<OutboxMessage> messages) : IOutboxStore
    {
        public List<OutboxMessage> Failed { get; } = [];

        public Task<IReadOnlyList<OutboxMessage>> ClaimBatchAsync(int batchSize, TimeSpan lease, DateTime nowUtc, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<OutboxMessage>>(messages
                .Where(m => m.PublishedOnUtc is null && m.DeadLetteredOnUtc is null && m.NextAttemptOnUtc <= nowUtc)
                .OrderBy(m => m.OccurredOnUtc).Take(batchSize).ToList());

        public Task MarkPublishedAsync(OutboxMessage message, DateTime nowUtc, CancellationToken cancellationToken)
        {
            messages.Single(m => m.Id == message.Id).PublishedOnUtc = nowUtc;
            return Task.CompletedTask;
        }

        public Task MarkFailedAsync(OutboxMessage message, string errorMessage, DateTime nowUtc, DateTime nextAttemptUtc, int maxAttempts, CancellationToken cancellationToken)
        {
            var stored = messages.Single(m => m.Id == message.Id);
            stored.Attempts++;
            stored.NextAttemptOnUtc = nextAttemptUtc;
            Failed.Add(stored);
            return Task.CompletedTask;
        }
    }

    private static (OutboxRelay Relay, List<OutboxMessage> Messages, InMemoryStore Store, IMessagePublisher Publisher) Create(int count)
    {
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var messages = Enumerable.Range(0, count)
            .Select(i => OutboxMessage.From(new ThingHappened(Guid.NewGuid(), $"m{i}") { OccurredOnUtc = start.AddSeconds(i) }, Registry))
            .ToList();
        var store = new InMemoryStore(messages);
        var publisher = Substitute.For<IMessagePublisher>();

        var services = new ServiceCollection().AddSingleton<IOutboxStore>(store).BuildServiceProvider();
        var relay = new OutboxRelay(
            services.GetRequiredService<IServiceScopeFactory>(), publisher,
            Options.Create(new OutboxOptions()), TimeProvider.System, NullLogger<OutboxRelay>.Instance);
        return (relay, messages, store, publisher);
    }

    [Fact]
    public async Task Publishes_due_messages_oldest_first_and_marks_them_published()
    {
        var (relay, messages, _, publisher) = Create(3);
        var order = new List<string>();
        publisher.PublishAsync(Arg.Do<OutboxMessage>(m => order.Add(m.Payload)), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

        var published = await relay.RelayOnceAsync(CancellationToken.None);

        Assert.Equal(3, published);
        Assert.All(messages, m => Assert.NotNull(m.PublishedOnUtc));
        Assert.Collection(order, p => Assert.Contains("m0", p), p => Assert.Contains("m1", p), p => Assert.Contains("m2", p));
    }

    [Fact]
    public async Task A_failure_stops_the_round_so_later_messages_cannot_overtake_and_schedules_a_retry()
    {
        var (relay, messages, store, publisher) = Create(3);
        publisher.PublishAsync(Arg.Any<OutboxMessage>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask, Task.FromException(new InvalidOperationException("broker down")));

        var published = await relay.RelayOnceAsync(CancellationToken.None);

        Assert.Equal(1, published);
        Assert.NotNull(messages[0].PublishedOnUtc);
        Assert.Null(messages[1].PublishedOnUtc);
        Assert.Null(messages[2].PublishedOnUtc);
        Assert.Single(store.Failed);
        Assert.Equal(1, messages[1].Attempts);
        Assert.True(messages[1].NextAttemptOnUtc > DateTime.UtcNow);
        await publisher.Received(2).PublishAsync(Arg.Any<OutboxMessage>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Nothing_due_publishes_nothing()
    {
        var (relay, _, _, publisher) = Create(0);

        Assert.Equal(0, await relay.RelayOnceAsync(CancellationToken.None));
        await publisher.DidNotReceive().PublishAsync(Arg.Any<OutboxMessage>(), Arg.Any<CancellationToken>());
    }
}
