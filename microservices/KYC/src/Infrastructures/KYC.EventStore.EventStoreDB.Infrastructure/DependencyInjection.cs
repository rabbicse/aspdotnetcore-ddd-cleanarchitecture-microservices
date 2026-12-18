using KurrentDB.Client;
using KYC.Write.Infrastructure.EventSourcing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace KYC.EventStore.EventStoreDB.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionStringName = "EventStoreDbConnection";

    /// <summary>
    /// Registers the KurrentDB client (singleton, disposed with the container) and the customer streams' store
    /// (<see cref="IEventStreamStore"/>). Required by both hosts: the customers live in their streams (ADR 0006).
    /// </summary>
    /// <exception cref="InvalidOperationException">The <c>ConnectionStrings:EventStoreDbConnection</c> setting is missing.</exception>
    public static IServiceCollection AddEventStoreInfrastructureServices(
        this IServiceCollection services,
        IConfiguration config)
    {
        var connectionString = config.GetConnectionString(ConnectionStringName)
            ?? throw new InvalidOperationException(
                $"Connection string 'ConnectionStrings:{ConnectionStringName}' is not configured.");

        // esdb:// (EventStoreDB) and kurrentdb:// connection strings are both accepted by the client.
        var settings = KurrentDBClientSettings.Create(connectionString);

        // Registered through a factory so the container owns (and disposes) the client.
        services.TryAddSingleton(_ => new KurrentDBClient(settings));
        services.Replace(ServiceDescriptor.Singleton<IEventStreamStore, KurrentEventStreamStore>());
        return services;
    }
}
