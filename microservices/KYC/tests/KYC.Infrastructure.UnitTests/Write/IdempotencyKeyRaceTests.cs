using KYC.Application.Abstractions.Idempotency;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.SeedWork;
using KYC.Write.Infrastructure.EventSourcing;
using Microsoft.Extensions.DependencyInjection;

namespace KYC.Infrastructure.UnitTests.Write;

/// <summary>
/// Two requests with one idempotency key at the same moment, when the event store refuses the second append before the
/// first one's event can be read: the second must still learn that its key is in use.
/// </summary>
public sealed class IdempotencyKeyRaceTests : IAsyncLifetime
{
    private EventSourcedWriteSide _side = null!;
    private LaggingEventStreamStore _lagging = null!;

    public Task InitializeAsync() => StartAsync(hiddenReads: 8);

    public async Task DisposeAsync() => await _side.DisposeAsync();

    private async Task StartAsync(int hiddenReads) => _side = await EventSourcedWriteSide.CreateAsync(services =>
    {
        var inner = (IEventStreamStore)services.Last(d => d.ServiceType == typeof(IEventStreamStore)).ImplementationInstance!;
        _lagging = new LaggingEventStreamStore(inner, hiddenReads);
        services.AddSingleton<IEventStreamStore>(_lagging);
    });

    /// <summary>The winner's registration, stored without the index row: the loser has only the stream to learn from.</summary>
    private Task<long> StoreWinnerAsync(Guid id, string key) => _side.Store.AppendAsync(
        CustomerStreams.Customer(id), ExpectedRevision.NoStream,
        [new CustomerEventSerializer().Serialize(
            EventSourcedWriteSide.NewCustomer(id: id).DomainEvents.Single(), EventMetadata.Capture([Record(key)]))],
        CancellationToken.None);

    private async Task SaveLoserAsync(Guid id, string key, string? owner = null)
    {
        await using var scope = _side.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().AddAsync(EventSourcedWriteSide.NewCustomer(owner, id));
        scope.ServiceProvider.GetRequiredService<IIdempotencyStore>().Add(Record(key));
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private static IdempotencyRecord Record(string key) =>
        new(key, "customers.create", new string('a', 64), 201, """{"id":"x"}""", EventSourcedWriteSide.Start);

    [Fact]
    public async Task The_second_request_is_key_in_use_although_the_first_ones_event_is_not_readable_yet()
    {
        var id = Guid.NewGuid();
        await StoreWinnerAsync(id, "same");

        await Assert.ThrowsAsync<IdempotencyKeyInUseException>(() => SaveLoserAsync(id, "same"));
    }

    [Fact]
    public async Task A_reservation_by_the_same_registration_is_recognised_although_it_is_not_readable_yet()
    {
        // Both requests found the owner free; the other one reserved it, for the same customer, in between.
        var id = Guid.NewGuid();
        await using (var winner = _side.Services.CreateAsyncScope())
        {
            await winner.ServiceProvider.GetRequiredService<OwnerReservations>().ReserveAsync("user-1", id, CancellationToken.None);
        }

        _lagging.HideNow(CustomerStreams.Owner("user-1"));
        await StoreWinnerAsync(id, "same");

        await Assert.ThrowsAsync<IdempotencyKeyInUseException>(() => SaveLoserAsync(id, "same", "user-1"));
    }

    [Fact]
    public async Task Another_key_in_the_stream_is_a_concurrency_conflict()
    {
        var id = Guid.NewGuid();
        await StoreWinnerAsync(id, "other");

        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => SaveLoserAsync(id, "mine"));
    }

    [Fact]
    public async Task An_event_that_never_becomes_readable_ends_as_a_concurrency_conflict()
    {
        await _side.DisposeAsync();
        await StartAsync(hiddenReads: int.MaxValue);
        var id = Guid.NewGuid();
        await StoreWinnerAsync(id, "same");

        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => SaveLoserAsync(id, "same"))
            .WaitAsync(TimeSpan.FromSeconds(10));
    }
}
