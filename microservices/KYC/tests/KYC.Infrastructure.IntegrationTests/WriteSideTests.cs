using System.Collections.Concurrent;
using KYC.Application.Abstractions;
using KYC.Application.Abstractions.Idempotency;
using KYC.Application.UseCases.Customers.IntegrationEvents;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.Enums;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;
using KYC.EventStore.EventStoreDB.Infrastructure;
using KYC.Infrastructure.IntegrationTests.Fixtures;
using KYC.Application.UseCases.Customers.Projections;
using KYC.Write.Infrastructure;
using KYC.Write.Infrastructure.EventSourcing;
using KYC.Write.Infrastructure.EventSourcing.Import;
using KYC.Write.Infrastructure.EventSourcing.Publishing;
using KYC.Write.Infrastructure.Persistence;
using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Mehedi.Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace KYC.Infrastructure.IntegrationTests;

/// <summary>Collects the domain events the unit of work dispatches.</summary>
public sealed class DispatchedEvents
{
    public ConcurrentBag<CustomerCreatedDomainEvent> Created { get; } = [];
}

public sealed class RecordingCreatedHandler(DispatchedEvents log) : INotificationHandler<DomainEventNotification<CustomerCreatedDomainEvent>>
{
    public Task Handle(
        DomainEventNotification<CustomerCreatedDomainEvent> notification, CancellationToken cancellationToken)
    {
        log.Created.Add(notification.DomainEvent);
        return Task.CompletedTask;
    }
}

/// <summary>
/// The event-sourced write side (ADR 0006) against a real EventStoreDB and a real relational database: customers live
/// in their <c>customer-{id}</c> streams; the database holds the idempotency index, the publisher's checkpoint, the
/// outbox and the inbox. Each provider runs the same tests: see <see cref="SqlServerWriteSideTests"/> and
/// <see cref="PostgresWriteSideTests"/>.
/// </summary>
[Trait("Category", "Integration")]
public abstract class WriteSideTests(IWriteStoreFixture sql, EventStoreDbFixture eventStore)
{
    private ServiceProvider BuildProvider(IReadOnlyDictionary<string, string?>? extra = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(sql.Settings)
            .AddInMemoryCollection(eventStore.Settings)
            .AddInMemoryCollection(extra ?? new Dictionary<string, string?>())
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<DispatchedEvents>();
        services.AddMediator(typeof(RecordingCreatedHandler).Assembly);
        services.AddSingleton<IIntegrationEventMapper, CustomerIntegrationEventMapper>();
        services.AddEventBus(bus => bus.AddEventsFromAssembly(typeof(KycTopics).Assembly));
        services.AddEventStoreInfrastructureServices(configuration);
        sql.AddWriteInfrastructure(services, configuration);
        services.AddSingleton<CustomerEventPublisher>();

        return services.BuildServiceProvider();
    }

    private static Customer NewCustomer(string lastName = "Lovelace", string? owner = null, Guid? id = null) =>
        Customer.Register(PersonName.Create("Ada", lastName), DateOfBirth.Create(new DateOnly(1990, 5, 17), TimeProvider.System),
            new Address("12 St James's Square", "London", "England", "United Kingdom", "SW1Y 4JH"), TimeProvider.System, owner, id);

    /// <summary>Saves a new customer in its own scope and returns its id.</summary>
    private static async Task<Guid> SaveNewAsync(ServiceProvider provider, Customer customer)
    {
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().AddAsync(customer);
        Assert.True(await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync());
        return customer.Id;
    }

    private static Task<Guid> SaveNewCustomerAsync(ServiceProvider provider, string lastName) =>
        SaveNewAsync(provider, NewCustomer(lastName));

    /// <summary>Loads a customer in a new scope, lets <paramref name="change"/> modify it, and saves.</summary>
    private static async Task ChangeAsync(ServiceProvider provider, Guid id, Action<Customer> change)
    {
        await using var scope = provider.CreateAsyncScope();
        var customer = await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().GetByIdAsync(id);
        Assert.NotNull(customer);
        change(customer);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    /// <summary>The customer rebuilt from its stream in a new scope (deleted ones too), or null.</summary>
    private static async Task<Customer?> LoadAsync(ServiceProvider provider, Guid id)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().GetByIdIncludingDeletedAsync(id);
    }

    private static async Task<IReadOnlyList<StoredEvent>> StreamAsync(ServiceProvider provider, string stream) =>
        await provider.GetRequiredService<IEventStreamStore>().ReadStreamAsync(stream, default);

    private static async Task<List<string>> EventTypesAsync(ServiceProvider provider, Guid id) =>
        (await StreamAsync(provider, CustomerStreams.Customer(id))).Select(e => e.EventType).ToList();

    /// <summary>
    /// Hands every event of the customer's stream to the publisher, as its subscription would, once it holds the lease.
    /// </summary>
    private static async Task PublishStreamAsync(ServiceProvider provider, Guid id)
    {
        var publisher = provider.GetRequiredService<CustomerEventPublisher>();
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var name = new EventSourcingOptions().Publisher.SubscriptionName;
            await CustomerEventPublisher.EnsureCheckpointAsync(
                db, provider.GetRequiredService<IEventStreamStore>(), name, TimeProvider.System, default);
            await db.SubscriptionCheckpoints.Where(c => c.Name == name).ExecuteUpdateAsync(set => set
                .SetProperty(c => c.LeaseOwner, publisher.LeaseOwner)
                .SetProperty(c => c.LeaseUntil, DateTime.UtcNow.AddHours(1)));
        }

        foreach (var stored in await StreamAsync(provider, CustomerStreams.Customer(id)))
        {
            await publisher.PublishAsync(stored, default);
        }
    }

    private async Task<List<OutboxMessage>> OutboxOfAsync(Guid id)
    {
        await using var verify = sql.CreateContext();
        return await verify.Set<OutboxMessage>().AsNoTracking().Where(m => m.Key == id.ToString()).ToListAsync();
    }

    #region Streams
    [Fact]
    public async Task A_saved_customer_is_rebuilt_from_its_stream_with_its_address()
    {
        using var provider = BuildProvider();
        var customer = NewCustomer();

        await SaveNewAsync(provider, customer);

        var loaded = await LoadAsync(provider, customer.Id);
        Assert.NotNull(loaded);
        Assert.Equal(("Ada", "Lovelace"), (loaded.Name.FirstName, loaded.Name.LastName));
        Assert.Equal(new DateOnly(1990, 5, 17), loaded.DateOfBirth.Value);
        Assert.Equal(customer.Address, loaded.Address);
        Assert.Equal(KYCStatus.Pending, loaded.Status);
        Assert.Equal(0, loaded.Version);
        Assert.Equal(["CustomerCreatedDomainEvent"], await EventTypesAsync(provider, customer.Id));
    }

    [Fact]
    public async Task Saving_dispatches_the_domain_events_in_process_and_marks_them_stored()
    {
        using var provider = BuildProvider();
        var customer = NewCustomer("Hopper");

        await SaveNewAsync(provider, customer);

        var domainEvent = Assert.Single(provider.GetRequiredService<DispatchedEvents>().Created, e => e.Id == customer.Id);
        Assert.Equal("Hopper", domainEvent.LastName);
        Assert.Empty(customer.DomainEvents);
        Assert.Equal(0, customer.Version);
    }

    [Fact]
    public async Task A_customer_saved_without_an_address_has_an_empty_one()
    {
        using var provider = BuildProvider();
        var id = await SaveNewAsync(provider, Customer.Register(
            PersonName.Create("Alan", "Turing"), DateOfBirth.Create(new DateOnly(1985, 6, 23), TimeProvider.System), null, TimeProvider.System));

        Assert.True((await LoadAsync(provider, id))!.Address.IsEmpty);
    }

    [Fact]
    public async Task Verification_and_rejection_are_appended_to_the_streams()
    {
        using var provider = BuildProvider();
        var verifiedId = await SaveNewCustomerAsync(provider, "Verified");
        var rejectedId = await SaveNewCustomerAsync(provider, "Rejected");

        await ChangeAsync(provider, verifiedId, customer => customer.Verify(TimeProvider.System));
        await ChangeAsync(provider, rejectedId, customer => customer.Reject("No match", TimeProvider.System));

        Assert.Equal(KYCStatus.Verified, (await LoadAsync(provider, verifiedId))!.Status);
        var rejected = (await LoadAsync(provider, rejectedId))!;
        Assert.Equal(KYCStatus.Rejected, rejected.Status);
        Assert.Equal("No match", rejected.RejectionReason);
        Assert.Equal("CustomerVerifiedDomainEvent", (await EventTypesAsync(provider, verifiedId))[^1]);
        Assert.Equal("CustomerRejectedDomainEvent", (await EventTypesAsync(provider, rejectedId))[^1]);
    }

    [Fact]
    public async Task Updating_a_loaded_customer_appends_the_new_details_and_resets_the_status()
    {
        using var provider = BuildProvider();
        var id = await SaveNewCustomerAsync(provider, "Before");
        await ChangeAsync(provider, id, customer => customer.Verify(TimeProvider.System));

        await ChangeAsync(provider, id, customer => customer.UpdateDetails(
            PersonName.Create("Grace", "After"), DateOfBirth.Create(new DateOnly(1985, 12, 9), TimeProvider.System), null,
            TimeProvider.System));

        var stored = (await LoadAsync(provider, id))!;
        Assert.Equal(("Grace", "After"), (stored.Name.FirstName, stored.Name.LastName));
        Assert.Equal(new DateOnly(1985, 12, 9), stored.DateOfBirth.Value);
        Assert.True(stored.Address.IsEmpty);
        Assert.Equal(KYCStatus.Pending, stored.Status);
        Assert.Equal(2, stored.Version);
    }

    [Fact]
    public async Task A_deleted_customer_keeps_its_stream_but_is_not_found_and_a_repeated_delete_changes_nothing()
    {
        using var provider = BuildProvider();
        var id = await SaveNewCustomerAsync(provider, "Deleted");

        await ChangeAsync(provider, id, customer => customer.Delete(TimeProvider.System));

        await using var scope = provider.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ICustomerRepository>();
        Assert.Null(await repository.GetByIdAsync(id));
        var deleted = await repository.GetByIdIncludingDeletedAsync(id);
        Assert.NotNull(deleted);
        Assert.True(deleted.IsDeleted);
        deleted.Delete(TimeProvider.System);
        Assert.Empty(deleted.DomainEvents);
        Assert.Equal(["CustomerCreatedDomainEvent", "CustomerDeletedDomainEvent"], await EventTypesAsync(provider, id));
    }

    [Fact]
    public async Task Two_requests_changing_one_customer_at_once_save_one_change_and_the_other_is_a_conflict()
    {
        using var provider = BuildProvider();
        var id = await SaveNewCustomerAsync(provider, "Raced");
        await using var first = provider.CreateAsyncScope();
        await using var second = provider.CreateAsyncScope();

        // Both load revision 0 before either saves.
        var a = (await first.ServiceProvider.GetRequiredService<ICustomerRepository>().GetByIdAsync(id))!;
        var b = (await second.ServiceProvider.GetRequiredService<ICustomerRepository>().GetByIdAsync(id))!;
        a.Verify(TimeProvider.System);
        b.Reject("Blurry", TimeProvider.System);

        Assert.True(await first.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync());
        await Assert.ThrowsAsync<ConcurrencyConflictException>(
            () => second.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync());

        Assert.Equal(KYCStatus.Verified, (await LoadAsync(provider, id))!.Status);
        Assert.Equal(2, (await EventTypesAsync(provider, id)).Count);
    }

    [Fact]
    public async Task The_snapshot_reader_sees_deleted_customers_so_the_read_side_can_forget_them()
    {
        using var provider = BuildProvider();
        var id = await SaveNewCustomerAsync(provider, "Snapshot");
        await ChangeAsync(provider, id, customer => customer.Delete(TimeProvider.System));

        await using var read = provider.CreateAsyncScope();
        var reader = read.ServiceProvider.GetRequiredService<ICustomerSnapshotReader>();
        var snapshot = await reader.GetAsync(id, default);

        Assert.NotNull(snapshot);
        Assert.True(snapshot.IsDeleted);
        Assert.Equal(("Ada", "Snapshot", "London", "United Kingdom"), (snapshot.FirstName, snapshot.LastName, snapshot.City, snapshot.Country));
        Assert.Null(await reader.GetAsync(Guid.NewGuid(), default));
    }
    #endregion

    #region Ownership
    [Fact]
    public async Task The_owner_and_the_submission_time_are_stored_and_the_owner_is_held_until_the_customer_is_deleted()
    {
        using var provider = BuildProvider();
        var owner = $"user-{Guid.NewGuid():N}";
        var before = DateTime.UtcNow.AddSeconds(-1);
        var id = await SaveNewAsync(provider, NewCustomer("Owned", owner));

        var stored = (await LoadAsync(provider, id))!;
        Assert.Equal(owner, stored.OwnerId);
        Assert.NotNull(stored.DetailsChangedAt);
        Assert.InRange(stored.DetailsChangedAt.Value, before, DateTime.UtcNow.AddSeconds(1));

        await using (var scope = provider.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<ICustomerRepository>();
            Assert.True(await repository.ExistsForOwnerAsync(owner));
            Assert.False(await repository.ExistsForOwnerAsync(owner + "-other"));
        }

        // A deleted customer gives the owner up: the user may register again.
        await ChangeAsync(provider, id, customer => customer.Delete(TimeProvider.System));
        await using (var scope = provider.CreateAsyncScope())
        {
            Assert.False(await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().ExistsForOwnerAsync(owner));
        }

        var again = await SaveNewAsync(provider, NewCustomer("Again", owner));
        Assert.Equal(owner, (await LoadAsync(provider, again))!.OwnerId);
        Assert.Equal(
            [OwnerReservations.ReservedEventType, OwnerReservations.ReleasedEventType, OwnerReservations.ReservedEventType],
            (await StreamAsync(provider, CustomerStreams.Owner(owner))).Select(e => e.EventType));
    }

    [Fact]
    public async Task A_customer_without_an_owner_reserves_nothing()
    {
        using var provider = BuildProvider();
        var id = await SaveNewCustomerAsync(provider, "Unowned");

        Assert.Null((await LoadAsync(provider, id))!.OwnerId);
    }

    [Fact]
    public async Task Two_registrations_that_both_passed_the_owner_check_leave_one_customer_and_the_other_is_refused()
    {
        using var provider = BuildProvider();
        var owner = $"user-{Guid.NewGuid():N}";
        await using var first = provider.CreateAsyncScope();
        await using var second = provider.CreateAsyncScope();
        var customers = new[] { NewCustomer("First", owner), NewCustomer("Second", owner) };

        // Both ask first, before either has saved: neither sees a customer.
        foreach (var (scope, customer) in new[] { first, second }.Zip(customers))
        {
            var repository = scope.ServiceProvider.GetRequiredService<ICustomerRepository>();
            Assert.False(await repository.ExistsForOwnerAsync(owner));
            await repository.AddAsync(customer);
        }

        Assert.True(await first.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync());
        await Assert.ThrowsAsync<OwnerAlreadyHasCustomerException>(
            () => second.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync());

        Assert.NotNull(await LoadAsync(provider, customers[0].Id));
        Assert.Null(await LoadAsync(provider, customers[1].Id));
    }

    [Fact]
    public async Task Concurrent_registrations_of_one_owner_with_different_keys_register_exactly_one_customer()
    {
        using var provider = BuildProvider();
        var owner = $"user-{Guid.NewGuid():N}";
        const int requests = 8;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var running = Enumerable.Range(0, requests).Select(async i =>
        {
            // One scope per request, like the API.
            await using var scope = provider.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var handler = new KYC.Application.UseCases.Customers.Commands.CreateCustomerCommandHandler(
                services.GetRequiredService<ICustomerRepository>(),
                services.GetRequiredService<IUnitOfWork>(),
                services.GetRequiredService<IIdempotencyStore>(),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<KYC.Application.UseCases.Customers.Commands.CreateCustomerCommandHandler>.Instance,
                TimeProvider.System,
                KYC.Application.Abstractions.Identity.SystemCaller.Instance);
            var command = new KYC.Application.UseCases.Customers.Commands.CreateCustomerCommand
            {
                FirstName = "Ada",
                LastName = "Racer",
                Dob = new DateTime(1990, 5, 17),
                OwnerId = owner,
                IdempotencyKey = $"signup-{i}",
            };

            await start.Task;
            return await handler.Handle(command, CancellationToken.None);
        }).ToList();
        start.SetResult();
        var results = await Task.WhenAll(running);

        var winner = Assert.Single(results, result => result.IsSuccess);
        Assert.All(results.Where(result => !result.IsSuccess),
            result => Assert.Equal(Mehedi.Application.SharedKernel.Enums.ResultStatus.Conflict, result.Status));
        Assert.Equal(owner, (await LoadAsync(provider, winner.Value!.Body!.Id))!.OwnerId);
        Assert.Single(await StreamAsync(provider, CustomerStreams.Owner(owner)));
    }
    #endregion

    #region Idempotency
    [Fact]
    public async Task Two_requests_storing_the_same_idempotency_key_at_once_commit_once_and_the_other_is_key_in_use()
    {
        using var provider = BuildProvider();
        var key = $"it-{Guid.NewGuid():N}";
        // A keyed registration derives the customer id from the key: both requests land on the same stream.
        var id = Guid.NewGuid();
        var customers = new[] { NewCustomer("First", id: id), NewCustomer("Second", id: id) };

        async Task<Exception?> SaveAsync(Customer customer)
        {
            await using var scope = provider.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().AddAsync(customer);
            scope.ServiceProvider.GetRequiredService<IIdempotencyStore>().Add(
                new IdempotencyRecord(key, "customers.create", new string('a', 64), 201, "{}", DateTime.UtcNow));
            try
            {
                await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
                return null;
            }
            catch (Exception exception)
            {
                return exception;
            }
        }

        var outcomes = await Task.WhenAll(customers.Select(SaveAsync));

        Assert.Single(outcomes, outcome => outcome is null);
        Assert.IsType<IdempotencyKeyInUseException>(Assert.Single(outcomes, outcome => outcome is not null));
        Assert.Single(await StreamAsync(provider, CustomerStreams.Customer(id)));
        await using var verify = sql.CreateContext();
        Assert.Equal(1, await verify.IdempotencyKeys.CountAsync(r => r.Key == key));
    }

    [Fact]
    public async Task A_record_whose_index_write_was_lost_is_recovered_from_the_stream_and_the_index_repaired()
    {
        using var provider = BuildProvider();
        var key = $"it-{Guid.NewGuid():N}";
        var id = Guid.NewGuid();
        await using (var scope = provider.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().AddAsync(NewCustomer(id: id));
            scope.ServiceProvider.GetRequiredService<IIdempotencyStore>().Add(
                new IdempotencyRecord(key, "customers.create", new string('b', 64), 201, "{}", DateTime.UtcNow));
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        // The process stopped between the append and the index write.
        await using (var context = sql.CreateContext())
        {
            await context.IdempotencyKeys.Where(r => r.Key == key).ExecuteDeleteAsync();
        }

        await using (var scope = provider.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IIdempotencyStore>();
            Assert.Null(await store.FindAsync(key, default));
            Assert.Equal(201, (await store.FindAsync(key, id, default))!.StatusCode);
        }

        await using var verify = sql.CreateContext();
        Assert.Equal(1, await verify.IdempotencyKeys.CountAsync(r => r.Key == key));
    }
    #endregion

    #region Publishing: subscription, outbox, relay
    [Fact]
    public async Task Publishing_stages_each_integration_event_once_with_the_stored_event_id()
    {
        using var provider = BuildProvider();
        var customer = NewCustomer("Outboxed");
        customer.Verify(TimeProvider.System);
        await SaveNewAsync(provider, customer);

        await PublishStreamAsync(provider, customer.Id);
        await PublishStreamAsync(provider, customer.Id); // the subscription delivers at least once

        var messages = await OutboxOfAsync(customer.Id);
        Assert.Equal(["kyc.customer-created.v1", "kyc.customer-verified.v1"], messages.Select(m => m.EventName).Order().ToArray());
        Assert.All(messages, m => Assert.Null(m.PublishedOnUtc));
        Assert.All(messages, m => Assert.Equal(KycTopics.Customers, m.Topic));
        Assert.All(messages, m => Assert.Contains($"\"customerId\":\"{customer.Id}\"", m.Payload));
        var stored = await StreamAsync(provider, CustomerStreams.Customer(customer.Id));
        Assert.Equal(stored.Select(e => e.EventId).Order(), messages.Select(m => m.Id).Order());
    }

    [Fact]
    public async Task The_running_publisher_follows_the_store_from_its_checkpoint()
    {
        var settings = new Dictionary<string, string?>
        {
            ["EventSourcing:Publisher:SubscriptionName"] = $"it-{Guid.NewGuid():N}",
        };
        using var provider = BuildProvider(settings);
        var before = await SaveNewCustomerAsync(provider, "BeforeTheCheckpoint");

        // Like the hosts' start: the checkpoint starts at the current end, so earlier events are not published.
        await provider.InitializeCustomerEventStoreAsync();
        var publisher = provider.GetRequiredService<CustomerEventPublisher>();
        await ((IHostedService)publisher).StartAsync(default);
        try
        {
            var after = await SaveNewCustomerAsync(provider, "AfterTheCheckpoint");

            var deadline = DateTime.UtcNow.AddSeconds(30);
            while ((await OutboxOfAsync(after)).Count == 0 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(200);
            }

            Assert.Equal("kyc.customer-created.v1", Assert.Single(await OutboxOfAsync(after)).EventName);
            Assert.Empty(await OutboxOfAsync(before));

            await using var verify = sql.CreateContext();
            var checkpoint = await verify.SubscriptionCheckpoints.AsNoTracking()
                .SingleAsync(c => c.Name == settings["EventSourcing:Publisher:SubscriptionName"]);
            Assert.Equal(publisher.LeaseOwner, checkpoint.LeaseOwner);
        }
        finally
        {
            await ((IHostedService)publisher).StopAsync(default);
        }
    }

    [Fact]
    public async Task The_relay_store_claims_publishes_and_backs_off()
    {
        using var provider = BuildProvider();
        var id = await SaveNewCustomerAsync(provider, "Relayed");
        await PublishStreamAsync(provider, id);

        var now = DateTime.UtcNow.AddMinutes(1);
        await using var context = sql.CreateContext();
        var store = new EfOutboxStore<ApplicationDbContext>(context);

        var claimed = (await store.ClaimBatchAsync(1000, TimeSpan.FromSeconds(30), now, default))
            .Single(m => m.Key == id.ToString());
        Assert.DoesNotContain(
            await store.ClaimBatchAsync(1000, TimeSpan.FromSeconds(30), now, default), m => m.Id == claimed.Id);

        await store.MarkFailedAsync(claimed, "broker down", now, now.AddMinutes(5), maxAttempts: 10, default);
        Assert.DoesNotContain(
            await store.ClaimBatchAsync(1000, TimeSpan.FromSeconds(30), now.AddMinutes(1), default), m => m.Id == claimed.Id);

        var retried = (await store.ClaimBatchAsync(1000, TimeSpan.FromSeconds(30), now.AddMinutes(6), default))
            .Single(m => m.Id == claimed.Id);
        Assert.Equal(1, retried.Attempts);
        await store.MarkPublishedAsync(retried, now.AddMinutes(6), default);

        await using var verify = sql.CreateContext();
        var stored = await verify.Set<OutboxMessage>().AsNoTracking().SingleAsync(m => m.Id == claimed.Id);
        Assert.NotNull(stored.PublishedOnUtc);
        Assert.Null(stored.LockId);
        Assert.Null(stored.DeadLetteredOnUtc);
    }

    [Fact]
    public async Task The_inbox_records_an_event_once_per_consumer()
    {
        var eventId = Guid.NewGuid();
        await using (var context = sql.CreateContext())
        {
            context.Set<InboxMessage>().Add(new InboxMessage
            {
                EventId = eventId, Consumer = "kyc-projections", EventName = "kyc.customer-created.v1", ProcessedOnUtc = DateTime.UtcNow,
            });
            context.Set<InboxMessage>().Add(new InboxMessage
            {
                EventId = eventId, Consumer = "audit", EventName = "kyc.customer-created.v1", ProcessedOnUtc = DateTime.UtcNow,
            });
            await context.SaveChangesAsync();
        }

        await using var again = sql.CreateContext();
        again.Set<InboxMessage>().Add(new InboxMessage
        {
            EventId = eventId, Consumer = "kyc-projections", EventName = "kyc.customer-created.v1", ProcessedOnUtc = DateTime.UtcNow,
        });
        await Assert.ThrowsAnyAsync<DbUpdateException>(() => again.SaveChangesAsync());
    }
    #endregion

    #region Documents
    [Fact]
    public async Task Documents_are_appended_with_the_customer_and_rebuilt_with_it()
    {
        using var provider = BuildProvider();
        var id = await SaveNewCustomerAsync(provider, "Documented");
        Guid selfieId = default, passportId = default;

        await ChangeAsync(provider, id, customer =>
        {
            selfieId = customer.RequestDocumentUpload(DocumentKind.Selfie, "image/png", 10, TimeProvider.System).Id;
            passportId = customer.RequestDocumentUpload(DocumentKind.IdentityDocument, "application/pdf", 20, TimeProvider.System).Id;
        });
        await ChangeAsync(provider, id, customer => customer.CompleteDocumentUpload(selfieId, 10, "image/png", TimeProvider.System));

        var loaded = (await LoadAsync(provider, id))!;
        Assert.Equal(2, loaded.Documents.Count);
        var selfie = Assert.Single(loaded.Documents, d => d.Id == selfieId);
        Assert.Equal((DocumentKind.Selfie, "image/png", 10L, DocumentStatus.Uploaded),
            (selfie.Kind, selfie.ContentType, selfie.Size, selfie.Status));
        Assert.NotNull(selfie.UploadedAt);
        Assert.Equal(DocumentStatus.Pending, Assert.Single(loaded.Documents, d => d.Id == passportId).Status);
    }

    [Fact]
    public async Task The_upload_is_published_once_and_the_snapshot_lists_only_uploaded_documents()
    {
        using var provider = BuildProvider();
        var id = await SaveNewCustomerAsync(provider, "Uploaded");
        Guid uploadedId = default;
        await ChangeAsync(provider, id, customer =>
        {
            uploadedId = customer.RequestDocumentUpload(DocumentKind.ProofOfAddress, "application/pdf", 5, TimeProvider.System).Id;
            customer.RequestDocumentUpload(DocumentKind.Selfie, "image/jpeg", 6, TimeProvider.System);
        });
        await ChangeAsync(provider, id, customer => customer.CompleteDocumentUpload(uploadedId, 5, "application/pdf", TimeProvider.System));
        await PublishStreamAsync(provider, id);

        await using var read = provider.CreateAsyncScope();
        var snapshot = await read.ServiceProvider.GetRequiredService<ICustomerSnapshotReader>().GetAsync(id, default);
        var listed = Assert.Single(snapshot!.Documents);
        Assert.Equal((uploadedId, "ProofOfAddress", "application/pdf", 5L), (listed.DocumentId, listed.Kind, listed.ContentType, listed.Size));

        var names = (await OutboxOfAsync(id)).Select(m => m.EventName).ToList();
        Assert.Equal(1, names.Count(name => name == "kyc.customer-document-uploaded.v1"));
    }
    #endregion

    #region Migration from the relational customers
    // The table names are the tests' own constants, the values parameters.
#pragma warning disable EF1002
    private static async Task InsertLegacyCustomerAsync(
        ApplicationDbContext context, string table, Guid id, string status, string? owner, bool deleted = false)
    {
        // A null goes in as a NULL literal: raw SQL parameters need a CLR type the provider maps.
        var reason = status == "Rejected" ? "{3}" : "NULL";
        var ownerValue = owner is null ? "NULL" : "{5}";
        await context.Database.ExecuteSqlRawAsync(
            $$"""
              INSERT INTO "{{table}}" ("Id", "FirstName", "LastName", "Dob", "Address_Street", "Address_City", "Address_State",
                "Address_Country", "Address_ZipCode", "Status", "RejectionReason", "IsDeleted", "OwnerId", "DetailsChangedAt")
              VALUES ({0}, 'Ada', 'Legacy', {1}, '1 Main St', 'London', '', 'UK', 'N1', {2}, {{reason}}, {4}, {{ownerValue}}, {6})
              """,
            id, new DateOnly(1990, 5, 17), status, "Blurry", deleted, owner ?? string.Empty,
            new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc));
    }

    private static async Task InsertLegacyDocumentAsync(ApplicationDbContext context, string table, Guid id, Guid customerId) =>
        await context.Database.ExecuteSqlRawAsync(
            $$"""
             INSERT INTO "{{table}}" ("Id", "CustomerId", "Kind", "ContentType", "Size", "Status", "RequestedAt", "UploadedAt")
             VALUES ({0}, {1}, 'Selfie', 'image/png', 42, 'Uploaded', {2}, {3})
             """,
            id, customerId, new DateTime(2026, 12, 15, 11, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 15, 11, 5, 0, DateTimeKind.Utc));

    private static async Task<int> CountAsync(ApplicationDbContext context, string table, Guid id) =>
        await context.Database.SqlQueryRaw<int>($$"""SELECT COUNT(*) AS "Value" FROM "{{table}}" WHERE "Id" = {0}""", id)
            .SingleAsync();
#pragma warning restore EF1002

    [Fact]
    public async Task The_migration_keeps_the_customers_in_the_renamed_legacy_tables()
    {
        var database = $"kyc_legacy_{Guid.NewGuid():N}"[..30];
        var (id, documentId) = (Guid.NewGuid(), Guid.NewGuid());
        await using (var context = sql.CreateContext(database))
        {
            var migrations = context.Database.GetMigrations().ToList();
            var index = migrations.FindIndex(m => m.EndsWith("_EventSourcedCustomers", StringComparison.Ordinal));
            Assert.True(index > 0);
            await context.Database.MigrateAsync(migrations[index - 1]);
            await InsertLegacyCustomerAsync(context, "Customer", id, "Verified", "user-legacy");
            await InsertLegacyDocumentAsync(context, "CustomerDocument", documentId, id);
        }

        await using (var context = sql.CreateContext(database))
        {
            await context.Database.MigrateAsync();
        }

        await using var verify = sql.CreateContext(database);
        Assert.Equal(1, await CountAsync(verify, "legacy_customers", id));
        Assert.Equal(1, await CountAsync(verify, "legacy_customer_documents", documentId));
        Assert.Equal(0, await verify.SubscriptionCheckpoints.CountAsync());
    }

    [Fact]
    public async Task The_owner_index_migration_still_stops_on_an_owner_with_two_live_customers_and_changes_nothing()
    {
        var database = $"kyc_guard_{Guid.NewGuid():N}"[..30];
        var owner = $"user-{Guid.NewGuid():N}";
        string before;
        await using (var context = sql.CreateContext(database))
        {
            var migrations = context.Database.GetMigrations().ToList();
            var index = migrations.FindIndex(m => m.EndsWith("_OneCustomerPerOwner", StringComparison.Ordinal));
            Assert.True(index > 0);
            before = migrations[index - 1];
            await context.Database.MigrateAsync(before);

            // What two racing registrations could leave behind before the index existed.
            await InsertLegacyCustomerAsync(context, "Customer", Guid.NewGuid(), "Pending", owner);
            await InsertLegacyCustomerAsync(context, "Customer", Guid.NewGuid(), "Pending", owner);
        }

        await using (var context = sql.CreateContext(database))
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(() => context.Database.MigrateAsync());
            Assert.Contains("OneCustomerPerOwner: 1 owner(s)", error.ToString(), StringComparison.Ordinal);
        }

        await using var verify = sql.CreateContext(database);
        Assert.Equal(before, (await verify.Database.GetAppliedMigrationsAsync()).Last());
    }

    [Fact]
    public async Task The_import_gives_each_legacy_customer_a_stream_once_and_reserves_its_live_owner()
    {
        using var provider = BuildProvider();
        var (verified, rejected, deleted, documentId) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (owner, deletedOwner) = ($"user-{Guid.NewGuid():N}", $"user-{Guid.NewGuid():N}");
        await using (var context = sql.CreateContext())
        {
            await InsertLegacyCustomerAsync(context, "legacy_customers", verified, "Verified", owner);
            await InsertLegacyCustomerAsync(context, "legacy_customers", rejected, "Rejected", null);
            await InsertLegacyCustomerAsync(context, "legacy_customers", deleted, "Pending", deletedOwner, deleted: true);
            await InsertLegacyDocumentAsync(context, "legacy_customer_documents", documentId, rejected);
        }

        LegacyImportResult first, second;
        await using (var scope = provider.CreateAsyncScope())
        {
            first = await scope.ServiceProvider.GetRequiredService<LegacyCustomerImport>().RunAsync(default);
        }

        await using (var scope = provider.CreateAsyncScope())
        {
            second = await scope.ServiceProvider.GetRequiredService<LegacyCustomerImport>().RunAsync(default);
        }

        Assert.Equal(new LegacyImportResult(3, 0, 1), first);
        Assert.Equal(new LegacyImportResult(0, 3, 0), second);

        var v = (await LoadAsync(provider, verified))!;
        Assert.Equal((KYCStatus.Verified, owner, "Legacy"), (v.Status, v.OwnerId, v.Name.LastName));
        var r = (await LoadAsync(provider, rejected))!;
        Assert.Equal((KYCStatus.Rejected, "Blurry"), (r.Status, r.RejectionReason));
        Assert.Equal(DocumentStatus.Uploaded, Assert.Single(r.Documents).Status);
        Assert.True((await LoadAsync(provider, deleted))!.IsDeleted);
        Assert.Equal(["CustomerImportedDomainEvent"], await EventTypesAsync(provider, verified));

        await using var check = provider.CreateAsyncScope();
        var repository = check.ServiceProvider.GetRequiredService<ICustomerRepository>();
        Assert.True(await repository.ExistsForOwnerAsync(owner));
        Assert.False(await repository.ExistsForOwnerAsync(deletedOwner));

        // The import is internal: it publishes nothing.
        await PublishStreamAsync(provider, verified);
        Assert.Empty(await OutboxOfAsync(verified));
    }
    #endregion
}

[Trait("Category", "Integration")]
public sealed class SqlServerWriteSideTests(SqlServerFixture sql, EventStoreDbFixture eventStore)
    : WriteSideTests(sql, eventStore), IClassFixture<SqlServerFixture>, IClassFixture<EventStoreDbFixture>;

[Trait("Category", "Integration")]
public sealed class PostgresWriteSideTests(PostgresFixture postgres, EventStoreDbFixture eventStore)
    : WriteSideTests(postgres, eventStore), IClassFixture<PostgresFixture>, IClassFixture<EventStoreDbFixture>;
