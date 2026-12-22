using System.Text;
using KYC.Infrastructure.IntegrationTests.Fixtures;
using KYC.Write.Infrastructure.EventSourcing;

namespace KYC.Infrastructure.IntegrationTests;

/// <summary>
/// <see cref="IEventStreamStore"/> on a real EventStoreDB through the KurrentDB client (ADR 0006): expected-revision
/// appends, reads, the end of <c>$all</c> and the prefix-filtered catch-up subscription.
/// </summary>
[Trait("Category", "Integration")]
public sealed class KurrentEventStreamStoreTests(EventStoreDbFixture eventStore) : IClassFixture<EventStoreDbFixture>, IDisposable
{
    private readonly (Microsoft.Extensions.DependencyInjection.ServiceProvider Provider, IEventStreamStore Store) _client =
        eventStore.CreateStore();

    private IEventStreamStore Store => _client.Store;

    public void Dispose() => _client.Provider.Dispose();

    private static EventToAppend Event(string type = "Something", string data = "{}", string metadata = "{}") =>
        new(Guid.NewGuid(), type, Encoding.UTF8.GetBytes(data), Encoding.UTF8.GetBytes(metadata));

    private static string NewStream(string prefix = "customer-") => prefix + Guid.NewGuid();

    [Fact]
    public async Task Appends_are_read_back_in_order_with_their_ids_types_data_metadata_and_revisions()
    {
        var stream = NewStream();
        var first = Event("First", """{"a":1}""", """{"traceParent":"00-x"}""");
        var second = Event("Second", """{"b":2}""");

        Assert.Equal(0, await Store.AppendAsync(stream, ExpectedRevision.NoStream, [first], default));
        Assert.Equal(1, await Store.AppendAsync(stream, 0, [second], default));

        var read = await Store.ReadStreamAsync(stream, default);
        Assert.Equal([first.EventId, second.EventId], read.Select(e => e.EventId));
        Assert.Equal(["First", "Second"], read.Select(e => e.EventType));
        Assert.Equal([0L, 1L], read.Select(e => e.Revision));
        Assert.Equal("""{"a":1}""", Encoding.UTF8.GetString(read[0].Data.Span));
        Assert.Equal("""{"traceParent":"00-x"}""", Encoding.UTF8.GetString(read[0].Metadata.Span));
        Assert.All(read, e => Assert.Equal(stream, e.Stream));
        Assert.True(read[1].Position > read[0].Position);
        Assert.Equal(DateTimeKind.Utc, read[0].CreatedUtc.Kind);

        var last = await Store.ReadLastEventAsync(stream, default);
        Assert.Equal(second.EventId, last!.EventId);
    }

    [Fact]
    public async Task A_missing_stream_reads_as_empty()
    {
        var stream = NewStream();

        Assert.Empty(await Store.ReadStreamAsync(stream, default));
        Assert.Null(await Store.ReadLastEventAsync(stream, default));
    }

    [Fact]
    public async Task A_stale_expected_revision_is_refused_and_changes_nothing()
    {
        var stream = NewStream();
        await Store.AppendAsync(stream, ExpectedRevision.NoStream, [Event()], default);

        var taken = await Assert.ThrowsAsync<WrongExpectedRevisionException>(
            () => Store.AppendAsync(stream, ExpectedRevision.NoStream, [Event()], default));
        var stale = await Assert.ThrowsAsync<WrongExpectedRevisionException>(
            () => Store.AppendAsync(NewStream(), 0, [Event()], default));

        Assert.Equal(0, taken.ActualRevision);
        Assert.Null(stale.ActualRevision);
        Assert.Single(await Store.ReadStreamAsync(stream, default));
    }

    [Fact]
    public async Task Appending_the_same_events_again_at_the_same_place_succeeds_once()
    {
        var stream = NewStream();
        var events = new[] { Event(), Event() };

        await Store.AppendAsync(stream, ExpectedRevision.NoStream, events, default);
        await Store.AppendAsync(stream, ExpectedRevision.NoStream, events, default);

        Assert.Equal(2, (await Store.ReadStreamAsync(stream, default)).Count);
    }

    [Fact]
    public async Task An_append_repeated_at_its_expected_revision_after_it_was_written_succeeds_without_a_second_copy()
    {
        // What EventStoreRetry relies on: the first attempt was written, its answer lost on a leader change, and the
        // same events are appended again at the same expected revision.
        var stream = NewStream();
        await Store.AppendAsync(stream, ExpectedRevision.NoStream, [Event()], default);
        var change = new[] { Event("Second"), Event("Third") };

        var first = await Store.AppendAsync(stream, 0, change, default);
        var repeated = await Store.AppendAsync(stream, 0, change, default);

        Assert.Equal(2, first);
        Assert.Equal(first, repeated);
        Assert.Equal(3, (await Store.ReadStreamAsync(stream, default)).Count);

        // Other events at that revision are still a concurrency conflict.
        await Assert.ThrowsAsync<WrongExpectedRevisionException>(() => Store.AppendAsync(stream, 0, [Event()], default));
    }

    [Fact]
    public async Task The_subscription_catches_up_after_a_position_then_follows_live_appends_of_its_prefix_only()
    {
        var before = NewStream();
        await Store.AppendAsync(before, ExpectedRevision.NoStream, [Event()], default);
        var end = await Store.ReadEndPositionAsync(default);
        Assert.NotNull(end);

        var stored = NewStream();
        var other = NewStream("customerowner-");
        var storedEvent = Event("Stored");
        await Store.AppendAsync(stored, ExpectedRevision.NoStream, [storedEvent], default);
        await Store.AppendAsync(other, ExpectedRevision.NoStream, [Event()], default);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var live = Event("Live");
        var seen = new List<StoredEvent>();
        await foreach (var e in Store.SubscribeAsync(end, "customer-", timeout.Token))
        {
            seen.Add(e);
            if (e.EventId == storedEvent.EventId)
            {
                await Store.AppendAsync(stored, 0, [live], timeout.Token);
            }

            if (e.EventId == live.EventId)
            {
                break;
            }
        }

        // Nothing at or before the position, nothing of the owner reservations (customerowner- is another prefix).
        Assert.DoesNotContain(seen, e => e.Stream == before);
        Assert.DoesNotContain(seen, e => e.Stream == other);
        Assert.Equal([storedEvent.EventId, live.EventId], seen.Where(e => e.Stream == stored).Select(e => e.EventId));
    }
}
