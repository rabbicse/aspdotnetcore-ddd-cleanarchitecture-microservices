using KYC.Application.UseCases.Customers.IntegrationEvents;
using KYC.Application.UseCases.Customers.Projections;
using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using System.Collections.Concurrent;
using KYC.Application.Abstractions;
using KYC.Application.Abstractions.Idempotency;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.ValueObjects;
using KYC.Infrastructure.IntegrationTests.Fixtures;
using Mehedi.Mediator;
using Mehedi.Application.SharedKernel.Services;
using KYC.Domain.SeedWork;
using Mehedi.Application.SharedKernel.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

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

/// <summary>Stands in for EventStoreDB: remembers what the unit of work asked to append.</summary>
public sealed class RecordingEventStore : IEventStoreRepository
{
    public ConcurrentBag<EventStoreEvent> Stored { get; } = [];

    public Task StoreAsync(IEnumerable<EventStoreEvent> eventStores)
    {
        foreach (var stored in eventStores)
        {
            Stored.Add(stored);
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
    }
}

/// <summary>
/// The write side against a real database. Each provider runs the same tests: see
/// <see cref="SqlServerWriteSideTests"/> and <see cref="PostgresWriteSideTests"/>.
/// </summary>
[Trait("Category", "Integration")]
public abstract class WriteSideTests(IWriteStoreFixture sql)
{
    private ServiceProvider BuildProvider()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(sql.Settings)
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<DispatchedEvents>();
        services.AddSingleton<RecordingEventStore>();
        services.AddSingleton<IEventStoreRepository>(provider => provider.GetRequiredService<RecordingEventStore>());
        services.AddMediator(typeof(RecordingCreatedHandler).Assembly);
        services.AddSingleton<IIntegrationEventMapper, CustomerIntegrationEventMapper>();
        services.AddEventBus(bus => bus.AddEventsFromAssembly(typeof(KycTopics).Assembly));
        sql.AddWriteInfrastructure(services, configuration);

        return services.BuildServiceProvider();
    }

    private static Customer NewCustomer(string lastName = "Lovelace") =>
        Customer.Register(PersonName.Create("Ada", lastName), DateOfBirth.Create(new DateOnly(1990, 5, 17), TimeProvider.System),
            new Address("12 St James's Square", "London", "England", "United Kingdom", "SW1Y 4JH"), TimeProvider.System);

    [Fact]
    public async Task A_saved_customer_can_be_read_back_with_its_address()
    {
        using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ICustomerRepository>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        var customer = NewCustomer();
        await repository.AddAsync(customer);
        var saved = await unitOfWork.SaveChangesAsync();

        Assert.True(saved);

        // Read through a brand-new context so nothing comes from the change tracker.
        await using var verify = sql.CreateContext();
        var stored = await verify.Customers.AsNoTracking().SingleAsync(c => c.Id == customer.Id);
        Assert.Equal("Ada", stored.Name.FirstName);
        Assert.Equal("Lovelace", stored.Name.LastName);
        Assert.Equal(new DateOnly(1990, 5, 17), stored.DateOfBirth.Value);
        Assert.Equal(customer.Address, stored.Address);
    }

    [Fact]
    public async Task Saving_dispatches_the_domain_events_and_clears_them_from_the_aggregate()
    {
        using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ICustomerRepository>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var dispatched = provider.GetRequiredService<DispatchedEvents>();
        var eventStore = provider.GetRequiredService<RecordingEventStore>();

        var customer = NewCustomer("Hopper");
        await repository.AddAsync(customer);
        await unitOfWork.SaveChangesAsync();

        var domainEvent = Assert.Single(dispatched.Created);
        Assert.Equal(customer.Id, domainEvent.Id);
        Assert.Equal("Hopper", domainEvent.LastName);
        Assert.Empty(customer.DomainEvents);

        // The same event is also appended to the event store, keyed by the aggregate id.
        var stored = Assert.Single(eventStore.Stored);
        Assert.Equal(customer.Id.ToString(), stored.AggregateId.ToString());
        Assert.False(string.IsNullOrWhiteSpace(stored.Data));
    }

    [Fact]
    public async Task A_customer_saved_without_an_address_is_stored_with_empty_address_fields()
    {
        using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ICustomerRepository>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        var customer = Customer.Register(
            PersonName.Create("Alan", "Turing"), DateOfBirth.Create(new DateOnly(1985, 6, 23), TimeProvider.System), null, TimeProvider.System);
        await repository.AddAsync(customer);
        await unitOfWork.SaveChangesAsync();

        await using var verify = sql.CreateContext();
        var stored = await verify.Customers.AsNoTracking().SingleAsync(c => c.Id == customer.Id);
        Assert.True(stored.Address.IsEmpty);
    }

    [Fact]
    public async Task The_same_customer_can_be_loaded_through_the_repository()
    {
        using var provider = BuildProvider();

        Guid id;
        await using (var writeScope = provider.CreateAsyncScope())
        {
            var customer = NewCustomer("Johnson");
            await writeScope.ServiceProvider.GetRequiredService<ICustomerRepository>().AddAsync(customer);
            await writeScope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
            id = customer.Id;
        }

        await using var readScope = provider.CreateAsyncScope();
        var loaded = await readScope.ServiceProvider.GetRequiredService<ICustomerRepository>().GetByIdAsync(id);

        Assert.NotNull(loaded);
        Assert.Equal("Johnson", loaded.Name.LastName);
    }

    /// <summary>Saves a new customer in its own scope and returns its id.</summary>
    private static async Task<Guid> SaveNewCustomerAsync(ServiceProvider provider, string lastName)
    {
        await using var scope = provider.CreateAsyncScope();
        var customer = NewCustomer(lastName);
        await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().AddAsync(customer);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        return customer.Id;
    }

    /// <summary>Loads a customer in a new scope, lets <paramref name="change"/> modify it, and saves.</summary>
    private static async Task ChangeAsync(ServiceProvider provider, Guid id, Action<Customer> change)
    {
        await using var scope = provider.CreateAsyncScope();
        var customer = await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().GetByIdAsync(id);
        Assert.NotNull(customer);
        change(customer);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    [Fact]
    public async Task A_new_customer_is_stored_as_pending()
    {
        using var provider = BuildProvider();
        var id = await SaveNewCustomerAsync(provider, "Pending");

        await using var verify = sql.CreateContext();
        var stored = await verify.Customers.AsNoTracking().SingleAsync(c => c.Id == id);
        Assert.Equal(KYC.Domain.Enums.KYCStatus.Pending, stored.Status);
        Assert.Null(stored.RejectionReason);
        Assert.False(stored.IsDeleted);
    }

    [Fact]
    public async Task Verification_and_rejection_are_persisted_and_their_events_dispatched()
    {
        using var provider = BuildProvider();
        var verifiedId = await SaveNewCustomerAsync(provider, "Verified");
        var rejectedId = await SaveNewCustomerAsync(provider, "Rejected");
        var eventStore = provider.GetRequiredService<RecordingEventStore>();

        await ChangeAsync(provider, verifiedId, customer => customer.Verify(TimeProvider.System));
        await ChangeAsync(provider, rejectedId, customer => customer.Reject("No match", TimeProvider.System));

        await using var verify = sql.CreateContext();
        var verified = await verify.Customers.AsNoTracking().SingleAsync(c => c.Id == verifiedId);
        var rejected = await verify.Customers.AsNoTracking().SingleAsync(c => c.Id == rejectedId);
        Assert.Equal(KYC.Domain.Enums.KYCStatus.Verified, verified.Status);
        Assert.Equal(KYC.Domain.Enums.KYCStatus.Rejected, rejected.Status);
        Assert.Equal("No match", rejected.RejectionReason);

        Assert.Contains(eventStore.Stored, e => e.AggregateId == verifiedId.ToString() && e.MessageType == "CustomerVerifiedDomainEvent");
        Assert.Contains(eventStore.Stored, e => e.AggregateId == rejectedId.ToString() && e.MessageType == "CustomerRejectedDomainEvent");
    }

    [Fact]
    public async Task Updating_a_loaded_customer_saves_the_new_details_and_resets_the_status()
    {
        using var provider = BuildProvider();
        var id = await SaveNewCustomerAsync(provider, "Before");
        await ChangeAsync(provider, id, customer => customer.Verify(TimeProvider.System));

        await ChangeAsync(provider, id, customer => customer.UpdateDetails(
            PersonName.Create("Grace", "After"),
            DateOfBirth.Create(new DateOnly(1985, 12, 9), TimeProvider.System),
            null,
            TimeProvider.System));

        await using var verify = sql.CreateContext();
        var stored = await verify.Customers.AsNoTracking().SingleAsync(c => c.Id == id);
        Assert.Equal("Grace", stored.Name.FirstName);
        Assert.Equal("After", stored.Name.LastName);
        Assert.Equal(new DateOnly(1985, 12, 9), stored.DateOfBirth.Value);
        Assert.True(stored.Address.IsEmpty);
        Assert.Equal(KYC.Domain.Enums.KYCStatus.Pending, stored.Status);
    }

    [Fact]
    public async Task A_deleted_customer_stays_in_the_table_but_is_invisible_to_queries()
    {
        using var provider = BuildProvider();
        var id = await SaveNewCustomerAsync(provider, "Deleted");

        await ChangeAsync(provider, id, customer => customer.Delete(TimeProvider.System));

        await using var verify = sql.CreateContext();
        Assert.False(await verify.Customers.AnyAsync(c => c.Id == id));

        var row = await verify.Customers.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == id);
        Assert.True(row.IsDeleted);

        await using var scope = provider.CreateAsyncScope();
        Assert.Null(await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().GetByIdAsync(id));
    }

    #region Ownership
    [Fact]
    public async Task The_owner_and_the_submission_time_are_stored_and_the_owner_is_found()
    {
        using var provider = BuildProvider();
        var owner = $"user-{Guid.NewGuid():N}";
        var before = DateTime.UtcNow.AddSeconds(-1);
        Guid id;
        await using (var scope = provider.CreateAsyncScope())
        {
            var customer = Customer.Register(PersonName.Create("Ada", "Owned"),
                DateOfBirth.Create(new DateOnly(1990, 5, 17), TimeProvider.System), null, TimeProvider.System, owner);
            await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().AddAsync(customer);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
            id = customer.Id;
        }

        await using var verify = sql.CreateContext();
        var stored = await verify.Customers.AsNoTracking().SingleAsync(c => c.Id == id);
        Assert.Equal(owner, stored.OwnerId);
        Assert.NotNull(stored.DetailsChangedAt);
        Assert.InRange(stored.DetailsChangedAt.Value, before, DateTime.UtcNow.AddSeconds(1));

        await using (var scope = provider.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<ICustomerRepository>();
            Assert.True(await repository.ExistsForOwnerAsync(owner));
            Assert.False(await repository.ExistsForOwnerAsync(owner + "-other"));
        }

        // A deleted customer no longer counts: the user may register again.
        await ChangeAsync(provider, id, customer => customer.Delete(TimeProvider.System));
        await using (var scope = provider.CreateAsyncScope())
        {
            Assert.False(await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().ExistsForOwnerAsync(owner));
        }
    }

    [Fact]
    public async Task A_customer_without_an_owner_is_stored_with_a_null_owner()
    {
        using var provider = BuildProvider();
        var id = await SaveNewCustomerAsync(provider, "Unowned");

        await using var verify = sql.CreateContext();
        Assert.Null((await verify.Customers.AsNoTracking().SingleAsync(c => c.Id == id)).OwnerId);
    }

    private static Customer OwnedCustomer(string owner) => Customer.Register(PersonName.Create("Ada", "Owned"),
        DateOfBirth.Create(new DateOnly(1990, 5, 17), TimeProvider.System), null, TimeProvider.System, owner);

    private async Task<int> LiveCustomersOfAsync(string owner)
    {
        await using var verify = sql.CreateContext();
        return await verify.Customers.AsNoTracking().CountAsync(c => c.OwnerId == owner);
    }

    [Fact]
    public async Task Two_registrations_that_both_passed_the_owner_check_leave_one_customer_and_the_other_is_refused()
    {
        using var provider = BuildProvider();
        var owner = $"user-{Guid.NewGuid():N}";
        await using var first = provider.CreateAsyncScope();
        await using var second = provider.CreateAsyncScope();

        // Both ask first, before either has saved: neither sees a customer.
        foreach (var scope in new[] { first, second })
        {
            var repository = scope.ServiceProvider.GetRequiredService<ICustomerRepository>();
            Assert.False(await repository.ExistsForOwnerAsync(owner));
            await repository.AddAsync(OwnedCustomer(owner));
        }

        Assert.True(await first.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync());
        var refused = await Assert.ThrowsAsync<OwnerAlreadyHasCustomerException>(
            () => second.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync());

        Assert.IsAssignableFrom<DbUpdateException>(refused.InnerException);
        Assert.Equal(1, await LiveCustomersOfAsync(owner));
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
            // One scope per request, like the API: its own context, connection and transaction.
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

        Assert.Single(results, result => result.IsSuccess);
        Assert.All(results.Where(result => !result.IsSuccess),
            result => Assert.Equal(Mehedi.Application.SharedKernel.Enums.ResultStatus.Conflict, result.Status));
        Assert.Equal(1, await LiveCustomersOfAsync(owner));
    }

    [Fact]
    public async Task The_owner_index_migration_stops_on_an_owner_with_two_live_customers_and_changes_nothing()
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
            context.Customers.AddRange(OwnedCustomer(owner), OwnedCustomer(owner));
            await context.SaveChangesAsync();
        }

        await using (var context = sql.CreateContext(database))
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(() => context.Database.MigrateAsync());
            Assert.Contains("OneCustomerPerOwner: 1 owner(s)", error.ToString(), StringComparison.Ordinal);
        }

        await using (var verify = sql.CreateContext(database))
        {
            Assert.Equal(before, (await verify.Database.GetAppliedMigrationsAsync()).Last());
            Assert.Equal(2, await verify.Customers.AsNoTracking().CountAsync(c => c.OwnerId == owner));
        }
    }
    #endregion

    #region Transactional outbox
    [Fact]
    public async Task Saving_writes_the_integration_events_to_the_outbox_in_the_same_transaction()
    {
        using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ICustomerRepository>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        var customer = NewCustomer("Outboxed");
        customer.Verify(TimeProvider.System);
        await repository.AddAsync(customer);
        await unitOfWork.SaveChangesAsync();

        await using var verify = sql.CreateContext();
        var messages = await verify.Set<OutboxMessage>().AsNoTracking()
            .Where(m => m.Key == customer.Id.ToString()).OrderBy(m => m.OccurredOnUtc).ThenBy(m => m.EventName).ToListAsync();
        Assert.Equal(["kyc.customer-created.v1", "kyc.customer-verified.v1"], messages.Select(m => m.EventName).Order().ToArray());
        Assert.All(messages, m => Assert.Null(m.PublishedOnUtc));
        Assert.All(messages, m => Assert.Equal(KycTopics.Customers, m.Topic));
        Assert.Contains($"\"customerId\":\"{customer.Id}\"", messages[0].Payload);
    }

    [Fact]
    public async Task A_failed_save_leaves_no_outbox_message_behind()
    {
        using var provider = BuildProvider();
        var customer = NewCustomer("Twice");

        await using (var first = provider.CreateAsyncScope())
        {
            await first.ServiceProvider.GetRequiredService<ICustomerRepository>().AddAsync(customer);
            await first.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        // Same id again: the primary key violation rolls the whole transaction back, outbox row included.
        var duplicate = NewCustomer("Twice");
        typeof(KYC.Domain.SeedWork.Entity<Guid>).GetProperty("Id")!.SetValue(duplicate, customer.Id);
        await using (var second = provider.CreateAsyncScope())
        {
            await second.ServiceProvider.GetRequiredService<ICustomerRepository>().AddAsync(duplicate);
            await Assert.ThrowsAnyAsync<DbUpdateException>(
                () => second.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync());
        }

        await using var verify = sql.CreateContext();
        Assert.Equal(1, await verify.Set<OutboxMessage>().CountAsync(m => m.Key == customer.Id.ToString()));
    }

    [Fact]
    public async Task The_relay_store_claims_publishes_and_backs_off()
    {
        using var provider = BuildProvider();
        var customer = NewCustomer("Relayed");
        await using (var scope = provider.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().AddAsync(customer);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        var now = DateTime.UtcNow.AddMinutes(1);
        await using var context = sql.CreateContext();
        var store = new EfOutboxStore<KYC.Write.Infrastructure.Persistence.ApplicationDbContext>(context);

        var claimed = (await store.ClaimBatchAsync(1000, TimeSpan.FromSeconds(30), now, default))
            .Single(m => m.Key == customer.Id.ToString());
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
    #endregion

    #region Worker support: inbox and snapshots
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

    [Fact]
    public async Task The_snapshot_reader_sees_deleted_customers_so_the_read_side_can_forget_them()
    {
        using var provider = BuildProvider();
        var customer = NewCustomer("Snapshot");
        await using (var scope = provider.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().AddAsync(customer);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await using (var scope = provider.CreateAsyncScope())
        {
            var loaded = await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().GetByIdAsync(customer.Id);
            loaded!.Delete(TimeProvider.System);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await using var read = provider.CreateAsyncScope();
        var snapshot = await read.ServiceProvider.GetRequiredService<ICustomerSnapshotReader>().GetAsync(customer.Id, default);

        Assert.NotNull(snapshot);
        Assert.True(snapshot.IsDeleted);
        Assert.Equal(("Ada", "Snapshot", "London", "United Kingdom"), (snapshot.FirstName, snapshot.LastName, snapshot.City, snapshot.Country));
        Assert.Null(await read.ServiceProvider.GetRequiredService<ICustomerSnapshotReader>().GetAsync(Guid.NewGuid(), default));
    }
    #endregion

    #region Documents
    [Fact]
    public async Task Documents_are_saved_with_the_customer_and_loaded_with_it()
    {
        using var provider = BuildProvider();
        var id = await SaveNewCustomerAsync(provider, "Documented");
        Guid selfieId = default, passportId = default;

        // A document added to a customer that is already stored: the owned row must be inserted, not updated.
        await ChangeAsync(provider, id, customer =>
        {
            selfieId = customer.RequestDocumentUpload(Domain.Enums.DocumentKind.Selfie, "image/png", 10, TimeProvider.System).Id;
            passportId = customer.RequestDocumentUpload(Domain.Enums.DocumentKind.IdentityDocument, "application/pdf", 20, TimeProvider.System).Id;
        });
        await ChangeAsync(provider, id, customer => customer.CompleteDocumentUpload(selfieId, 10, "image/png", TimeProvider.System));

        await using var scope = provider.CreateAsyncScope();
        var loaded = await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().GetByIdAsync(id);

        Assert.NotNull(loaded);
        Assert.Equal(2, loaded.Documents.Count);
        var selfie = Assert.Single(loaded.Documents, d => d.Id == selfieId);
        Assert.Equal((Domain.Enums.DocumentKind.Selfie, "image/png", 10L, Domain.Enums.DocumentStatus.Uploaded),
            (selfie.Kind, selfie.ContentType, selfie.Size, selfie.Status));
        Assert.NotNull(selfie.UploadedAt);
        Assert.Equal(Domain.Enums.DocumentStatus.Pending, Assert.Single(loaded.Documents, d => d.Id == passportId).Status);
    }

    [Fact]
    public async Task The_upload_reaches_the_outbox_and_the_snapshot_lists_only_uploaded_documents()
    {
        using var provider = BuildProvider();
        var id = await SaveNewCustomerAsync(provider, "Uploaded");
        Guid uploadedId = default;
        await ChangeAsync(provider, id, customer =>
        {
            uploadedId = customer.RequestDocumentUpload(Domain.Enums.DocumentKind.ProofOfAddress, "application/pdf", 5, TimeProvider.System).Id;
            customer.RequestDocumentUpload(Domain.Enums.DocumentKind.Selfie, "image/jpeg", 6, TimeProvider.System);
        });
        await ChangeAsync(provider, id, customer => customer.CompleteDocumentUpload(uploadedId, 5, "application/pdf", TimeProvider.System));

        await using var read = provider.CreateAsyncScope();
        var snapshot = await read.ServiceProvider.GetRequiredService<ICustomerSnapshotReader>().GetAsync(id, default);
        var listed = Assert.Single(snapshot!.Documents);
        Assert.Equal((uploadedId, "ProofOfAddress", "application/pdf", 5L), (listed.DocumentId, listed.Kind, listed.ContentType, listed.Size));

        await using var verify = sql.CreateContext();
        var names = await verify.Set<OutboxMessage>().AsNoTracking()
            .Where(m => m.Key == id.ToString())
            .Select(m => m.EventName)
            .ToListAsync();
        Assert.Equal(1, names.Count(name => name == "kyc.customer-document-uploaded.v1"));
    }
    #endregion

    [Fact]
    public async Task Two_requests_storing_the_same_idempotency_key_at_once_commit_once_and_the_other_is_key_in_use()
    {
        using var provider = BuildProvider();
        var key = $"it-{Guid.NewGuid():N}";
        var customers = new[] { NewCustomer("First"), NewCustomer("Second") };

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
        await using var verify = sql.CreateContext();
        var ids = customers.Select(c => c.Id).ToList();
        Assert.Equal(1, await verify.Customers.CountAsync(c => ids.Contains(c.Id)));
        Assert.Equal(1, await verify.IdempotencyKeys.CountAsync(r => r.Key == key));
    }

    [Fact]
    public async Task A_deleted_customer_is_found_for_a_repeated_delete_which_changes_nothing()
    {
        using var provider = BuildProvider();
        var customer = NewCustomer("Deleted");
        await using (var scope = provider.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().AddAsync(customer);
            customer.Delete(TimeProvider.System);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await using var again = provider.CreateAsyncScope();
        var repository = again.ServiceProvider.GetRequiredService<ICustomerRepository>();
        Assert.Null(await repository.GetByIdAsync(customer.Id));
        var deleted = await repository.GetByIdIncludingDeletedAsync(customer.Id);

        Assert.NotNull(deleted);
        deleted.Delete(TimeProvider.System);
        Assert.Empty(deleted.DomainEvents);
    }
}

[Trait("Category", "Integration")]
public sealed class SqlServerWriteSideTests(SqlServerFixture sql) : WriteSideTests(sql), IClassFixture<SqlServerFixture>;

[Trait("Category", "Integration")]
public sealed class PostgresWriteSideTests(PostgresFixture postgres) : WriteSideTests(postgres), IClassFixture<PostgresFixture>;
