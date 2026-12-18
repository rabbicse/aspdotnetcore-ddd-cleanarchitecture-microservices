using System.Net;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using KYC.EventStore.EventStoreDB.Infrastructure;
using KYC.Write.Infrastructure.EventSourcing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace KYC.Infrastructure.IntegrationTests.Fixtures;

/// <summary>
/// One EventStoreDB container per test class, the same image as the compose stack (single node, insecure, in memory),
/// reached with an <c>esdb://</c> connection string like the hosts' configuration.
/// </summary>
public sealed class EventStoreDbFixture : IAsyncLifetime
{
    private const int Port = 2113;

    private readonly IContainer _container =
        new ContainerBuilder(Environment.GetEnvironmentVariable("KYC_TEST_EVENTSTORE_IMAGE") ?? "eventstore/eventstore:24.10.17")
            .WithEnvironment("EVENTSTORE_INSECURE", "true")
            .WithEnvironment("EVENTSTORE_CLUSTER_SIZE", "1")
            .WithEnvironment("EVENTSTORE_RUN_PROJECTIONS", "None")
            .WithEnvironment("EVENTSTORE_MEM_DB", "true")
            .WithPortBinding(Port, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request
                .ForPort(Port).ForPath("/health/live").ForStatusCode(HttpStatusCode.NoContent).ForStatusCode(HttpStatusCode.OK)))
            .Build();

    public string ConnectionString => $"esdb://{_container.Hostname}:{_container.GetMappedPublicPort(Port)}?tls=false";

    public IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
    {
        [$"ConnectionStrings:{DependencyInjection.ConnectionStringName}"] = ConnectionString,
    };

    public Task InitializeAsync() => _container.StartAsync();

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    /// <summary>A store on the container, registered the way the hosts do; dispose the provider to close the client.</summary>
    public (ServiceProvider Provider, IEventStreamStore Store) CreateStore()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(Settings).Build();
        var provider = new ServiceCollection().AddEventStoreInfrastructureServices(configuration).BuildServiceProvider();
        return (provider, provider.GetRequiredService<IEventStreamStore>());
    }
}
