using KYC.Application.Abstractions;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.SeedWork;
using KYC.EventDriven.Infrastructure;
using KYC.Write.Infrastructure.Outbox;
using KYC.Write.Infrastructure.Persistence;
using KYC.Write.Infrastructure.Repositories;
using Mehedi.Application.SharedKernel.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace KYC.Write.Infrastructure;

/// <summary>
/// Dependency injection for the provider-agnostic part of the write side. A provider project
/// (PostgreSQL or SQL Server) calls <see cref="AddWriteStore"/> with its <c>Use*</c> call.
/// </summary>
public static class DependencyInjection
{
    /// <summary>
    /// Registers <see cref="ApplicationDbContext"/> configured by <paramref name="configureProvider"/>, the unit of work,
    /// the outbox and the command repositories.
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

        return services
            .AddDbContext<ApplicationDbContext>(configureProvider)

            // The same scoped DbContext instance is exposed as the write-side abstraction.
            .AddScoped<IWriteDbContext>(provider => provider.GetRequiredService<ApplicationDbContext>())

            // The unit of work commits the transaction, dispatches domain events and appends to the event store.
            .AddScoped<IUnitOfWork, UnitOfWork>()

            // Integration events are stored in the same transaction, then a relay publishes them to Kafka.
            .AddScoped<IIntegrationEventOutbox, EfOutbox<ApplicationDbContext>>()
            .AddScoped<IOutboxStore, EfOutboxStore<ApplicationDbContext>>()

            .AddScoped<ICustomerRepository, CustomerRepository>();
    }
}
