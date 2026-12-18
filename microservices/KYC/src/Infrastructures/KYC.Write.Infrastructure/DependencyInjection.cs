using KYC.Application.Abstractions.Idempotency;
using KYC.Application.UseCases.Customers.Projections;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.SeedWork;
using KYC.Write.Infrastructure.EventSourcing;
using KYC.Write.Infrastructure.EventSourcing.Import;
using KYC.Write.Infrastructure.EventSourcing.Publishing;
using KYC.Write.Infrastructure.Persistence;
using Mehedi.Application.SharedKernel.Persistence;
using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace KYC.Write.Infrastructure;

/// <summary>
/// Dependency injection for the write side (ADR 0006): the customers live in their event store streams; the relational
/// write database (PostgreSQL or SQL Server, a provider project calls <see cref="AddWriteStore"/> with its <c>Use*</c>
/// call) keeps the idempotency index, the outbox, the inbox and the publisher's checkpoint. The event store itself
/// (<see cref="IEventStreamStore"/>) is registered by KYC.EventStore.EventStoreDB.Infrastructure, or replaced in tests.
/// </summary>
public static class DependencyInjection
{
    /// <summary>
    /// Registers <see cref="ApplicationDbContext"/> configured by <paramref name="configureProvider"/>, the event-sourced
    /// repository and unit of work, the owner reservations, the idempotency store and index, the snapshot reader (for
    /// KYC.Worker's projections), the legacy import, and the outbox with its relay (Mehedi.EventBus.Outbox;
    /// <c>Messaging:Outbox:RelayEnabled</c> turns the relay off). The publisher is added by <see cref="AddCustomerEventPublisher"/>.
    /// </summary>
    /// <param name="config">Binds the <c>EventSourcing</c> and <c>Idempotency</c> sections; defaults without it.</param>
    /// <remarks>Do not enable <c>EnableRetryOnFailure()</c> in <paramref name="configureProvider"/>: the publisher and the
    /// idempotency index manage their own transactions.</remarks>
    public static IServiceCollection AddWriteStore(
        this IServiceCollection services, Action<DbContextOptionsBuilder> configureProvider, IConfiguration? config = null)
    {
        ArgumentNullException.ThrowIfNull(configureProvider);

        // IOutbox stages integration events in ApplicationDbContext (the publisher does); the relay publishes them.
        services.AddEventBus(bus => bus.AddOutbox<ApplicationDbContext>());

        var eventSourcing = services.AddOptions<EventSourcingOptions>();
        var idempotency = services.AddOptions<IdempotencyOptions>();
        if (config is not null)
        {
            eventSourcing.Bind(config.GetSection(EventSourcingOptions.SectionName));
            idempotency.Bind(config.GetSection(IdempotencyOptions.SectionName));
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<CustomerEventSerializer>();

        return services
            .AddDbContext<ApplicationDbContext>(configureProvider)

            // The same scoped DbContext instance is exposed as the write-side abstraction.
            .AddScoped<IWriteDbContext>(provider => provider.GetRequiredService<ApplicationDbContext>())

            .AddScoped<CustomerStreamReader>()
            .AddScoped<CustomerSession>()
            .AddScoped<OwnerReservations>()
            .AddScoped<ICustomerRepository, EventSourcedCustomerRepository>()
            .AddScoped<IUnitOfWork, EventSourcedUnitOfWork>()
            .AddScoped<IIdempotencyIndex, EfIdempotencyIndex>()
            .AddScoped<EventSourcedIdempotencyStore>()
            .AddScoped<IIdempotencyStore>(provider => provider.GetRequiredService<EventSourcedIdempotencyStore>())
            .AddScoped<ICustomerSnapshotReader, CustomerSnapshotReader>()
            .AddScoped<LegacyCustomerImport>();
    }

    /// <summary>
    /// Runs <see cref="CustomerEventPublisher"/> in this process (the API) unless <c>EventSourcing:Publisher:Enabled</c>
    /// is false.
    /// </summary>
    public static IServiceCollection AddCustomerEventPublisher(this IServiceCollection services, IConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var enabled = config.GetSection(EventSourcingOptions.SectionName).GetValue("Publisher:Enabled", defaultValue: true);
        return enabled ? services.AddHostedService<CustomerEventPublisher>() : services;
    }

    /// <summary>
    /// Prepares the event-sourced write side before a host serves or consumes (ADR 0006): creates the publisher's
    /// checkpoint at the current end of the store if it has none, and runs the legacy import when
    /// <c>EventSourcing:ImportLegacyCustomers</c> is true. Both are idempotent.
    /// </summary>
    public static async Task InitializeCustomerEventStoreAsync(
        this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var options = provider.GetRequiredService<IOptions<EventSourcingOptions>>().Value;

        await CustomerEventPublisher.EnsureCheckpointAsync(
            provider.GetRequiredService<ApplicationDbContext>(),
            provider.GetRequiredService<IEventStreamStore>(),
            options.Publisher.SubscriptionName,
            provider.GetRequiredService<TimeProvider>(),
            cancellationToken);

        if (options.ImportLegacyCustomers)
        {
            await provider.GetRequiredService<LegacyCustomerImport>().RunAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Runs <see cref="IdempotencyKeyCleanup"/> in this process (the API, which stores the keys), with the
    /// <c>Idempotency</c> settings (<see cref="IdempotencyOptions"/>).
    /// </summary>
    public static IServiceCollection AddIdempotencyKeyCleanup(this IServiceCollection services, IConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);

        services.AddOptions<IdempotencyOptions>()
            .Bind(config.GetSection(IdempotencyOptions.SectionName))
            .Validate(o => o.KeyLifetime > TimeSpan.Zero && o.CleanupInterval > TimeSpan.Zero,
                "Idempotency:KeyLifetime and Idempotency:CleanupInterval must be positive.")
            .ValidateOnStart();
        services.TryAddSingleton(TimeProvider.System);
        return services.AddHostedService<IdempotencyKeyCleanup>();
    }
}
