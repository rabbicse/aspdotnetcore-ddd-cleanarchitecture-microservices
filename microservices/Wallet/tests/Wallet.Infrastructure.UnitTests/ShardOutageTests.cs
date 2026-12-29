using System.Net.Sockets;
using System.Reflection;
using Confluent.Kafka;
using Mehedi.EventBus;
using Mehedi.EventBus.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Wallet.Application.IntegrationEvents.Consumed;
using Wallet.Application.Sharding;
using Wallet.Infrastructure.Sharding;

namespace Wallet.Infrastructure.UnitTests;

/// <summary>
/// One shard that cannot be reached (docs/design/11-postgres-sharding-plan.md, section 8): what counts as an outage,
/// and the consumer that waits for the shard instead of dead-lettering, while a poison message is still dead-lettered.
/// </summary>
public class ShardOutageTests
{
    // PgBouncer's answer while the server is down, as the drill logged it.
    private static PostgresException PgBouncerLoginFailing() =>
        new("server login has been failing, cached error: server DNS lookup failed (server_login_retry)", "ERROR", "ERROR", "08P01");

    public static TheoryData<string, Exception, bool> Failures() => new()
    {
        { "PgBouncer: server login failing (08P01)", PgBouncerLoginFailing(), true },
        { "PgBouncer: query_wait_timeout (08P01)", new PostgresException("query_wait_timeout", "ERROR", "ERROR", "08P01"), true },
        { "server starting up (57P03)", new PostgresException("the database system is starting up", "FATAL", "FATAL", "57P03"), true },
        { "server shutting down (57P01)", new PostgresException("terminating connection due to administrator command", "FATAL", "FATAL", "57P01"), true },
        { "too many connections (53300)", new PostgresException("too many connections", "FATAL", "FATAL", "53300"), true },
        { "connection refused", new NpgsqlException("Failed to connect", new SocketException((int)SocketError.ConnectionRefused)), true },
        { "the save wraps the outage", new DbUpdateException("save failed", PgBouncerLoginFailing()), true },
        { "a unique violation (23505)", new PostgresException("duplicate key", "ERROR", "ERROR", "23505"), false },
        { "a serialization failure (40001) is the transaction's", new PostgresException("could not serialize", "ERROR", "ERROR", "40001"), false },
        { "the save wraps a constraint", new DbUpdateException("save failed", new PostgresException("check", "ERROR", "ERROR", "23514")), false },
        { "a use case's answer", new ConsumerFailedException("NotFound"), false },
        { "a bug", new InvalidOperationException("bug"), false },
        { "a driver error that is not transient", new NpgsqlException("bad"), false },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public void Only_a_shard_that_cannot_be_reached_is_an_outage(string what, Exception exception, bool outage)
    {
        Assert.True(ShardOutage.IsUnavailable(exception) == outage, what);
    }

    [Fact]
    public async Task The_dispatcher_waits_for_the_shard_and_hands_the_message_on_once_it_answers()
    {
        var inner = new ScriptedDispatcher(PgBouncerLoginFailing(), PgBouncerLoginFailing(), PgBouncerLoginFailing());
        var dispatcher = Retrying(inner);

        var outcome = await dispatcher.DispatchAsync(Message(), "wallet", CancellationToken.None);

        Assert.Equal(DispatchOutcome.Handled, outcome);
        Assert.Equal(4, inner.Calls);
    }

    [Fact]
    public async Task The_dispatcher_waits_for_a_virtual_shard_that_is_still_being_moved()
    {
        var inner = new ScriptedDispatcher(new ShardFrozenException(), new ShardFrozenException(), new ShardFrozenException());

        var outcome = await Retrying(inner).DispatchAsync(Message(), "wallet", CancellationToken.None);

        Assert.Equal(DispatchOutcome.Handled, outcome);
        Assert.Equal(4, inner.Calls);
    }

    [Fact]
    public async Task The_dispatcher_passes_any_other_failure_on_at_once()
    {
        var inner = new ScriptedDispatcher(new ConsumerFailedException("NotFound"));

        await Assert.ThrowsAsync<ConsumerFailedException>(() => Retrying(inner).DispatchAsync(Message(), "wallet", CancellationToken.None));
        Assert.Equal(1, inner.Calls);
    }

    [Fact]
    public async Task Stopping_the_worker_ends_the_wait()
    {
        var inner = new ScriptedDispatcher(Enumerable.Repeat<Exception>(PgBouncerLoginFailing(), 1000).ToArray());
        using var stopping = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Retrying(inner).DispatchAsync(Message(), "wallet", stopping.Token));
    }

    [Fact]
    public async Task Through_the_transport_an_unreachable_shard_is_retried_past_MaxAttempts_and_never_dead_lettered()
    {
        // Twice MaxAttempts failures because the shard is down, then it answers.
        var inner = new ScriptedDispatcher(Enumerable.Repeat<Exception>(PgBouncerLoginFailing(), 6).ToArray());
        var deadLetters = new DeadLetters();

        await ConsumeAsync(Retrying(inner), deadLetters);

        Assert.Equal(7, inner.Calls);
        Assert.Empty(deadLetters.Published);
    }

    [Fact]
    public async Task Through_the_transport_a_poison_message_is_still_dead_lettered_after_MaxAttempts()
    {
        var inner = new ScriptedDispatcher(Enumerable.Repeat<Exception>(new ConsumerFailedException("NotFound"), 10).ToArray());
        var deadLetters = new DeadLetters();

        await ConsumeAsync(Retrying(inner), deadLetters);

        Assert.Equal(MaxAttempts, inner.Calls);
        var deadLetter = Assert.Single(deadLetters.Published);
        Assert.Equal("wallet.dlq", deadLetter.Topic);
        Assert.Equal(typeof(ConsumerFailedException).FullName, deadLetter.Headers!["dlq-error-type"]);
    }

    private const int MaxAttempts = 3;

    private static ShardOutageRetryDispatcher Retrying(IMessageDispatcher inner) =>
        new(inner,
            Options.Create(new ShardOutageRetryOptions { InitialBackoff = TimeSpan.FromMilliseconds(1), MaxBackoff = TimeSpan.FromMilliseconds(4) }),
            TimeProvider.System,
            NullLogger<ShardOutageRetryDispatcher>.Instance);

    private static IncomingMessage Message() =>
        new("partners.card-charge-results", "key", ReadOnlyMemory<byte>.Empty,
            new Dictionary<string, string> { ["event-name"] = "partners.card-charge-approved.v1" }) { Position = "partners.card-charge-results[0]@1" };

    // The library's consumer loop for one message (KafkaConsumerService.ProcessAsync: MaxAttempts tries with backoff,
    // then the dead-letter topic), with the decorated dispatcher, as Wallet.Worker runs it.
    private static async Task ConsumeAsync(IMessageDispatcher dispatcher, IEventProducer deadLetters)
    {
        var service = new KafkaConsumerService(
            new KafkaOptions { BootstrapServers = "localhost:1" },
            new KafkaConsumerOptions
            {
                GroupId = "wallet",
                Topics = ["partners.card-charge-results"],
                DeadLetterTopic = "wallet.dlq",
                MaxAttempts = MaxAttempts,
                InitialBackoff = TimeSpan.FromMilliseconds(1),
                MaxBackoff = TimeSpan.FromMilliseconds(2),
            },
            dispatcher,
            deadLetters,
            TimeProvider.System,
            NullLogger<KafkaConsumerService>.Instance);
        var process = typeof(KafkaConsumerService).GetMethod("ProcessAsync", BindingFlags.Instance | BindingFlags.NonPublic)
                      ?? throw new InvalidOperationException("KafkaConsumerService.ProcessAsync is gone: check the library version.");
        var headers = new Headers { { "event-name", "partners.card-charge-approved.v1"u8.ToArray() } };
        var result = new ConsumeResult<string, byte[]>
        {
            TopicPartitionOffset = new TopicPartitionOffset("partners.card-charge-results", new Partition(0), new Offset(1)),
            Message = new Message<string, byte[]> { Key = "key", Value = [], Headers = headers },
        };
        await (Task)process.Invoke(service, [result, CancellationToken.None])!;
    }

    /// <summary>Throws the given failures in order, then handles the message.</summary>
    private sealed class ScriptedDispatcher(params Exception[] failures) : IMessageDispatcher
    {
        public int Calls { get; private set; }

        public Task<DispatchOutcome> DispatchAsync(IncomingMessage message, string consumerName, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            return Calls <= failures.Length ? Task.FromException<DispatchOutcome>(failures[Calls - 1]) : Task.FromResult(DispatchOutcome.Handled);
        }
    }

    private sealed class DeadLetters : IEventProducer
    {
        public List<OutgoingMessage> Published { get; } = [];

        public Task PublishAsync(OutgoingMessage message, CancellationToken cancellationToken = default)
        {
            Published.Add(message);
            return Task.CompletedTask;
        }
    }
}
