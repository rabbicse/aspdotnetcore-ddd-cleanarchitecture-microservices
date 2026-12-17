using Accounting.Application;
using Accounting.Infrastructure.Persistence;
using Mehedi.EventBus;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Accounting.Infrastructure.IntegrationTests;

/// <summary>Accounting.Worker's and Accounting.API's services on one test database (consumer off: tests dispatch).</summary>
public sealed class PostgresHarness : IAsyncDisposable
{
    private readonly ServiceProvider _services;

    public PostgresHarness(string connectionString)
    {
        ConnectionString = connectionString;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:AccountingConnection"] = connectionString,
            ["Messaging:Consumer:Enabled"] = "false",
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplications();
        services.AddAccountingInfrastructureServices(configuration);
        services.AddAccountingConsumers(configuration);
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    public string ConnectionString { get; }

    public IServiceProvider Services => _services;

    public AccountingDbContext CreateDbContext() => PostgresFixture.CreateDbContext(ConnectionString);

    public Task<DispatchOutcome> DispatchAsync(string topic, string eventName, IntegrationEvent @event)
    {
        var serializer = _services.GetRequiredService<IEventSerializer>();
        var message = new IncomingMessage(
            topic,
            @event.EventId.ToString(),
            serializer.Serialize(@event, @event.GetType()),
            new Dictionary<string, string> { [EventHeaders.EventName] = eventName });
        return _services.GetRequiredService<IMessageDispatcher>().DispatchAsync(message, "accounting", CancellationToken.None);
    }

    public ValueTask DisposeAsync() => _services.DisposeAsync();
}
