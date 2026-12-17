using Mehedi.EventBus;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Screening.Application;
using Screening.Application.UseCases.Sanctions.Repositories;
using Screening.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace Screening.Infrastructure.IntegrationTests;

/// <summary>
/// One PostgreSQL container per test class, migrated with the real EF migrations, and Screening.Worker's services
/// wired as in production (application, write store, outbox, inbox, handlers) minus the Kafka consumer and the relay.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    /// <summary>The consumer group the worker runs as.</summary>
    public const string Consumer = "screening";

    // Override with SCREENING_TEST_POSTGRES_IMAGE to use an image that is already pulled (offline or slow networks).
    private readonly PostgreSqlContainer _container =
        new PostgreSqlBuilder(Environment.GetEnvironmentVariable("SCREENING_TEST_POSTGRES_IMAGE") ?? "postgres:19-alpine").Build();

    private ServiceProvider? _services;

    // The settings recommended for PgBouncer in transaction pooling mode, so the tests run with them too.
    public string ConnectionString => _container.GetConnectionString() + ";No Reset On Close=true;Max Auto Prepare=0";

    public IServiceProvider Services => _services ?? throw new InvalidOperationException("The fixture is not initialised.");

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:ScreeningConnection"] = ConnectionString,
            ["ConnectionStrings:Kafka"] = "localhost:1",
            ["Messaging:Outbox:RelayEnabled"] = "false",
            ["Messaging:Consumer:Enabled"] = "false",
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplications();
        services.AddScreeningInfrastructureServices(configuration);
        services.AddScreeningConsumers(configuration);
        // Elasticsearch is not part of this fixture: candidates come straight from sanctions_entries.
        services.AddSingleton<ISanctionsMatcher, DatabaseSanctionsMatcher>();
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        await using var scope = _services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ScreeningDbContext>().Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (_services is not null)
        {
            await _services.DisposeAsync();
        }

        await _container.DisposeAsync();
    }

    /// <summary>Hands a message to the worker's pipeline, as the Kafka consumer would.</summary>
    public Task<DispatchOutcome> DispatchAsync(string topic, string eventName, IntegrationEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);

        var serializer = Services.GetRequiredService<IEventSerializer>();
        var message = new IncomingMessage(
            topic,
            Guid.NewGuid().ToString(),
            serializer.Serialize(@event, @event.GetType()),
            new Dictionary<string, string> { [EventHeaders.EventName] = eventName });
        return Services.GetRequiredService<IMessageDispatcher>().DispatchAsync(message, Consumer, CancellationToken.None);
    }

    public ScreeningDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<ScreeningDbContext>().UseNpgsql(ConnectionString).Options);
}
