using KYC.Application.Abstractions.Idempotency;
using KYC.Application.UseCases.Customers.Projections;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Enums;
using KYC.Domain.SeedWork;
using KYC.Write.Infrastructure.EventSourcing;
using KYC.Write.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace KYC.Infrastructure.UnitTests.Write;

/// <summary>
/// The customer's stream is its record (ADR 0006): saving appends with the expected revision, loading replays, the
/// owner reservation keeps one live customer per user, and idempotency records commit with the change.
/// </summary>
public sealed class EventSourcedWriteSideTests : IAsyncLifetime
{
    private EventSourcedWriteSide _side = null!;

    public async Task InitializeAsync() => _side = await EventSourcedWriteSide.CreateAsync();

    public async Task DisposeAsync() => await _side.DisposeAsync();

    private static IdempotencyRecord Record(string key, DateTime createdOn) =>
        new(key, "customers.create", new string('a', 64), 201, """{"id":"x"}""", createdOn);

    #region Streams
    [Fact]
    public async Task A_saved_customer_is_its_stream_and_loads_back_with_the_same_state()
    {
        var customer = EventSourcedWriteSide.NewCustomer("user-1");
        await _side.SaveNewAsync(customer);
        await _side.ChangeAsync(customer.Id, c => c.Reject("Blurry document", TimeProvider.System));
        await _side.ChangeAsync(customer.Id, c => c.RequestDocumentUpload(DocumentKind.Selfie, "image/png", 10, TimeProvider.System));

        var events = await _side.Store.ReadStreamAsync(CustomerStreams.Customer(customer.Id), CancellationToken.None);
        var loaded = await _side.LoadAsync(customer.Id);

        Assert.Equal(
            ["CustomerCreatedDomainEvent", "CustomerRejectedDomainEvent", "CustomerDocumentUploadRequestedDomainEvent"],
            events.Select(e => e.EventType));
        Assert.Empty(customer.DomainEvents);
        Assert.NotNull(loaded);
        Assert.Equal(2, loaded.Version);
        Assert.Equal(KYCStatus.Rejected, loaded.Status);
        Assert.Equal("Blurry document", loaded.RejectionReason);
        Assert.Equal("user-1", loaded.OwnerId);
        Assert.Equal("London", loaded.Address.City);
        Assert.Single(loaded.Documents);
    }

    [Fact]
    public async Task The_stored_event_id_is_the_domain_event_id()
    {
        var customer = EventSourcedWriteSide.NewCustomer();
        var eventId = customer.DomainEvents.Single().EventId;

        await _side.SaveNewAsync(customer);

        var stored = Assert.Single(await _side.Store.ReadStreamAsync(CustomerStreams.Customer(customer.Id), CancellationToken.None));
        Assert.Equal(eventId, stored.EventId);
    }

    [Fact]
    public async Task Two_changes_from_the_same_revision_store_one_and_the_other_is_a_concurrency_conflict()
    {
        var customer = EventSourcedWriteSide.NewCustomer();
        await _side.SaveNewAsync(customer);

        await using var first = _side.Services.CreateAsyncScope();
        await using var second = _side.Services.CreateAsyncScope();
        var a = (await first.ServiceProvider.GetRequiredService<ICustomerRepository>().GetByIdAsync(customer.Id))!;
        var b = (await second.ServiceProvider.GetRequiredService<ICustomerRepository>().GetByIdAsync(customer.Id))!;
        a.Verify(TimeProvider.System);
        b.Reject("Fails", TimeProvider.System);

        await first.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        await Assert.ThrowsAsync<ConcurrencyConflictException>(
            () => second.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync());

        Assert.Equal(KYCStatus.Verified, (await _side.LoadAsync(customer.Id))!.Status);
    }

    [Fact]
    public async Task A_deleted_customer_is_hidden_from_get_by_id_but_found_including_deleted_and_by_the_snapshot_reader()
    {
        var customer = EventSourcedWriteSide.NewCustomer();
        await _side.SaveNewAsync(customer);
        await _side.ChangeAsync(customer.Id, c => c.Delete(TimeProvider.System));

        await using var scope = _side.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ICustomerRepository>();
        Assert.Null(await repository.GetByIdAsync(customer.Id));
        Assert.True((await repository.GetByIdIncludingDeletedAsync(customer.Id))!.IsDeleted);
        var snapshot = await scope.ServiceProvider.GetRequiredService<ICustomerSnapshotReader>().GetAsync(customer.Id, CancellationToken.None);
        Assert.True(snapshot!.IsDeleted);
        Assert.Null(await scope.ServiceProvider.GetRequiredService<ICustomerSnapshotReader>().GetAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task Saving_publishes_nothing_itself_the_outbox_stays_empty()
    {
        await _side.SaveNewAsync(EventSourcedWriteSide.NewCustomer());

        await using var scope = _side.Services.CreateAsyncScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .Set<Mehedi.EventBus.Outbox.OutboxMessage>().ToListAsync());
    }

    [Fact]
    public async Task An_idempotent_repeat_appends_nothing()
    {
        var customer = EventSourcedWriteSide.NewCustomer();
        await _side.SaveNewAsync(customer);
        await _side.ChangeAsync(customer.Id, c => c.Verify(TimeProvider.System));
        await _side.ChangeAsync(customer.Id, c => c.Verify(TimeProvider.System));

        Assert.Equal(2, (await _side.Store.ReadStreamAsync(CustomerStreams.Customer(customer.Id), CancellationToken.None)).Count);
    }
    #endregion

    #region One live customer per owner
    [Fact]
    public async Task A_second_live_customer_for_an_owner_is_refused_and_nothing_of_it_is_stored()
    {
        await _side.SaveNewAsync(EventSourcedWriteSide.NewCustomer("user-2"));
        var second = EventSourcedWriteSide.NewCustomer("user-2");

        await Assert.ThrowsAsync<OwnerAlreadyHasCustomerException>(() => _side.SaveNewAsync(second));

        Assert.Null(await _side.LoadAsync(second.Id));
    }

    [Fact]
    public async Task The_owner_check_sees_the_live_customer_and_a_deleted_one_frees_the_owner()
    {
        var first = EventSourcedWriteSide.NewCustomer("user-3");
        await _side.SaveNewAsync(first);

        await using (var scope = _side.Services.CreateAsyncScope())
        {
            Assert.True(await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().ExistsForOwnerAsync("user-3"));
        }

        await _side.ChangeAsync(first.Id, c => c.Delete(TimeProvider.System));
        var again = EventSourcedWriteSide.NewCustomer("user-3");
        await _side.SaveNewAsync(again);

        var reservation = await _side.Store.ReadStreamAsync(CustomerStreams.Owner("user-3"), CancellationToken.None);
        Assert.Equal(
            [OwnerReservations.ReservedEventType, OwnerReservations.ReleasedEventType, OwnerReservations.ReservedEventType],
            reservation.Select(e => e.EventType));
        Assert.NotNull(await _side.LoadAsync(again.Id));
    }

    [Fact]
    public async Task Two_registrations_that_both_passed_the_owner_check_leave_one_customer()
    {
        var a = EventSourcedWriteSide.NewCustomer("user-4");
        var b = EventSourcedWriteSide.NewCustomer("user-4");

        var results = await Task.WhenAll(
            Task.Run(async () => { try { await _side.SaveNewAsync(a); return true; } catch (OwnerAlreadyHasCustomerException) { return false; } }),
            Task.Run(async () => { try { await _side.SaveNewAsync(b); return true; } catch (OwnerAlreadyHasCustomerException) { return false; } }));

        Assert.Single(results, saved => saved);
        Assert.Single(new[] { await _side.LoadAsync(a.Id), await _side.LoadAsync(b.Id) }, c => c is not null);
    }

    [Fact]
    public async Task A_reservation_whose_registration_never_stored_the_customer_is_taken_over_after_the_grace_period()
    {
        // A registration that reserved the owner and died before appending its customer.
        await using (var scope = _side.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<OwnerReservations>().ReserveAsync("user-5", Guid.NewGuid(), CancellationToken.None);
        }

        await Assert.ThrowsAsync<OwnerAlreadyHasCustomerException>(() => _side.SaveNewAsync(EventSourcedWriteSide.NewCustomer("user-5")));

        _side.Clock.Advance(TimeSpan.FromMinutes(1));
        var customer = EventSourcedWriteSide.NewCustomer("user-5");
        await _side.SaveNewAsync(customer);
        Assert.NotNull(await _side.LoadAsync(customer.Id));
    }
    #endregion

    #region Idempotency records
    [Fact]
    public async Task Staged_records_go_into_the_first_events_metadata_and_into_the_index()
    {
        var customer = EventSourcedWriteSide.NewCustomer();
        await using (var scope = _side.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().AddAsync(customer);
            scope.ServiceProvider.GetRequiredService<IIdempotencyStore>().Add(Record("k1", EventSourcedWriteSide.Start));
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        var stored = Assert.Single(await _side.Store.ReadStreamAsync(CustomerStreams.Customer(customer.Id), CancellationToken.None));
        Assert.Equal("k1", Assert.Single(EventMetadata.From(stored.Metadata).Idempotency).Key);
        await using var reader = _side.Services.CreateAsyncScope();
        Assert.NotNull(await reader.ServiceProvider.GetRequiredService<IIdempotencyStore>().FindAsync("k1", CancellationToken.None));
    }

    [Fact]
    public async Task A_record_missing_from_the_index_is_recovered_from_the_stream_and_the_index_repaired()
    {
        // The process stopped between the append and the index write: the record is only in the stream.
        var customer = EventSourcedWriteSide.NewCustomer();
        var serializer = new CustomerEventSerializer();
        await _side.Store.AppendAsync(CustomerStreams.Customer(customer.Id), ExpectedRevision.NoStream,
            [serializer.Serialize(customer.DomainEvents.Single(), EventMetadata.Capture([Record("k2", EventSourcedWriteSide.Start)]))],
            CancellationToken.None);

        await using var scope = _side.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IIdempotencyStore>();
        Assert.Null(await store.FindAsync("k2", CancellationToken.None));
        Assert.NotNull(await store.FindAsync("k2", customer.Id, CancellationToken.None));
        Assert.NotNull(await store.FindAsync("k2", CancellationToken.None));
    }

    [Fact]
    public async Task A_record_past_the_key_lifetime_is_not_recovered()
    {
        var customer = EventSourcedWriteSide.NewCustomer();
        await _side.Store.AppendAsync(CustomerStreams.Customer(customer.Id), ExpectedRevision.NoStream,
            [new CustomerEventSerializer().Serialize(customer.DomainEvents.Single(),
                EventMetadata.Capture([Record("k3", EventSourcedWriteSide.Start.AddHours(-25))]))],
            CancellationToken.None);

        await using var scope = _side.Services.CreateAsyncScope();
        Assert.Null(await scope.ServiceProvider.GetRequiredService<IIdempotencyStore>().FindAsync("k3", customer.Id, CancellationToken.None));
    }

    [Fact]
    public async Task A_second_registration_under_the_same_derived_id_and_key_is_key_in_use_and_stores_nothing()
    {
        var id = Guid.NewGuid();
        var first = EventSourcedWriteSide.NewCustomer("user-6", id);
        var second = EventSourcedWriteSide.NewCustomer("user-6", id);

        await using var loser = _side.Services.CreateAsyncScope();
        await loser.ServiceProvider.GetRequiredService<ICustomerRepository>().AddAsync(second);
        loser.ServiceProvider.GetRequiredService<IIdempotencyStore>().Add(Record("k4", EventSourcedWriteSide.Start));

        await using (var winner = _side.Services.CreateAsyncScope())
        {
            await winner.ServiceProvider.GetRequiredService<ICustomerRepository>().AddAsync(first);
            winner.ServiceProvider.GetRequiredService<IIdempotencyStore>().Add(Record("k4", EventSourcedWriteSide.Start));
            await winner.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await Assert.ThrowsAsync<IdempotencyKeyInUseException>(
            () => loser.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync());
        Assert.Single(await _side.Store.ReadStreamAsync(CustomerStreams.Customer(id), CancellationToken.None));
    }

    [Fact]
    public async Task The_cleanup_deletes_only_index_records_past_their_lifetime()
    {
        await using (var scope = _side.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            context.IdempotencyKeys.AddRange(
                Record("old", EventSourcedWriteSide.Start.AddHours(-25)), Record("fresh", EventSourcedWriteSide.Start.AddHours(-23)));
            await context.SaveChangesAsync();
        }

        await using var cleanup = _side.Services.CreateAsyncScope();
        var db = cleanup.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var purged = await IdempotencyKeyCleanup.PurgeExpiredAsync(db, TimeSpan.FromHours(24), EventSourcedWriteSide.Start, CancellationToken.None);

        Assert.Equal(1, purged);
        Assert.Equal(["fresh"], await db.IdempotencyKeys.Select(record => record.Key).ToListAsync());
    }
    #endregion
}
