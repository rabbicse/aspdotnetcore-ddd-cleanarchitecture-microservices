using KYC.Application.Abstractions.Idempotency;
using KYC.Application.UseCases.Customers.Projections;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.SeedWork;
using KYC.Write.Infrastructure.Persistence;
using KYC.Write.Infrastructure.Repositories;
using Mehedi.Application.SharedKernel.Persistence;
using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace KYC.Write.Infrastructure;

/// <summary>
/// Dependency injection for the provider-agnostic part of the write side. A provider project
/// (PostgreSQL or SQL Server) calls <see cref="AddWriteStore"/> with its <c>Use*</c> call.
/// </summary>
public static class DependencyInjection
{
    /// <summary>
    /// Registers <see cref="ApplicationDbContext"/> configured by <paramref name="configureProvider"/>, the unit of work,
    /// the command repositories, the customer snapshot reader (for KYC.Worker's projections) and the transactional
    /// outbox with its relay (Mehedi.EventBus.Outbox; <c>Messaging:Outbox:RelayEnabled</c> turns the relay off).
    /// </summary>
    /// <remarks>
    /// Do not enable <c>EnableRetryOnFailure()</c> in <paramref name="configureProvider"/>. The unit of work dispatches
    /// domain events after the commit, inside the block the execution strategy would re-run, and a retry would run it
    /// again with the events already cleared.
    /// </remarks>
    public static IServiceCollection AddWriteStore(
        this IServiceCollection services, Action<DbContextOptionsBuilder> configureProvider)
    {
        ArgumentNullException.ThrowIfNull(configureProvider);

        // IOutbox stages integration events in ApplicationDbContext; the relay publishes them through the transport.
        services.AddEventBus(bus => bus.AddOutbox<ApplicationDbContext>());

        // The provider projects replace it with one that knows their error codes.
        services.TryAddSingleton<IUniqueViolationDetector, NoUniqueViolationDetector>();

        return services
            .AddDbContext<ApplicationDbContext>(options =>
            {
                configureProvider(options);

                // Runs what the unit of work deferred to the commit of a transaction it joined (KYC.Worker's inbox).
                options.AddInterceptors(AfterCommitInterceptor.Instance);
            })

            // The same scoped DbContext instance is exposed as the write-side abstraction.
            .AddScoped<IWriteDbContext>(provider => provider.GetRequiredService<ApplicationDbContext>())

            // The unit of work commits the transaction, dispatches domain events and appends to the event store.
            .AddScoped<IUnitOfWork, UnitOfWork>()

            .AddScoped<ICustomerRepository, CustomerRepository>()
            .AddScoped<IIdempotencyStore, EfIdempotencyStore>()
            .AddScoped<ICustomerSnapshotReader, CustomerSnapshotReader>();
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
