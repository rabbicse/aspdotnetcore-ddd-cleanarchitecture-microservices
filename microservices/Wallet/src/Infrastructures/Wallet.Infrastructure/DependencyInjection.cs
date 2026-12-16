using Mehedi.EventBus;
using Mehedi.EventBus.Kafka;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wallet.Application.IntegrationEvents;
using Wallet.Infrastructure.Messaging;
using Wallet.Infrastructure.Persistence;

namespace Wallet.Infrastructure;

public static class DependencyInjection
{
    /// <summary>The database connection string's name (<c>ConnectionStrings:WalletConnection</c>).</summary>
    public const string ConnectionStringName = "WalletConnection";

    /// <summary>The Kafka bootstrap servers' connection string name (<c>ConnectionStrings:Kafka</c>), as in KYC.</summary>
    public const string KafkaConnectionStringName = "Kafka";

    /// <summary>Settings of the Kafka connection (<see cref="KafkaOptions"/>).</summary>
    public const string KafkaSectionName = "Messaging:Kafka";

    /// <summary>Settings of the outbox relay (<see cref="OutboxOptions"/>; <c>RelayEnabled</c> turns it off).</summary>
    public const string OutboxSectionName = "Messaging:Outbox";

    /// <summary>
    /// Registers Wallet's infrastructure: the write store on PostgreSQL (<see cref="WalletDbContext"/>, the unit of work,
    /// the "db" readiness check) and the event bus with Kafka as the transport and the transactional outbox, whose relay
    /// publishes the staged events (<c>Messaging:Outbox:RelayEnabled</c>; on in Wallet.API, off in Wallet.Worker).
    /// </summary>
    /// <exception cref="InvalidOperationException"><c>ConnectionStrings:WalletConnection</c> is missing.</exception>
    public static IServiceCollection AddWalletInfrastructureServices(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = configuration.GetConnectionString(ConnectionStringName)
            ?? throw new InvalidOperationException(
                $"Connection string 'ConnectionStrings:{ConnectionStringName}' is not configured.");

        // PostgreSQL through PgBouncer in transaction mode: no session state, and never EnableRetryOnFailure (a retry
        // would re-run the unit of work). Put "No Reset On Close=true;Max Auto Prepare=0" in the connection string.
        services.AddDbContext<WalletDbContext>(options => options.UseNpgsql(connectionString));
        services.AddScoped<Mehedi.Core.SharedKernel.IUnitOfWork, UnitOfWork>();
        services.AddHealthChecks().AddDbContextCheck<WalletDbContext>("db", tags: ["ready"]);

        // Integration events: staged in the write transaction (IOutbox), relayed to Kafka.
        services.AddOptions<OutboxOptions>().Bind(configuration.GetSection(OutboxSectionName));
        services.AddEventBus(bus => bus
            .AddEventsFromAssembly(typeof(WalletTopics).Assembly)
            .AddKafka(options =>
            {
                configuration.GetSection(KafkaSectionName).Bind(options);
                if (string.IsNullOrWhiteSpace(options.BootstrapServers))
                {
                    options.BootstrapServers = configuration.GetConnectionString(KafkaConnectionStringName) ?? string.Empty;
                }
            })
            .AddOutbox<WalletDbContext>());

        // TODO(wallet): the repository, the idempotency-key table (key + stored response, written in the same
        //   transaction as the change), optimistic concurrency on wallets.version, the ledger, and the fake card
        //   gateway (always approves).
        return services;
    }

    /// <summary>
    /// Registers Wallet.Worker's consumer: the handlers in Wallet.Application behind the idempotent inbox (outermost
    /// filter, same database), and the Kafka consumer group on the topics of <see cref="ConsumerSettings"/>. Failures
    /// are retried with backoff, then dead-lettered to <c>wallet.dlq</c>. <c>Messaging:Consumer:Enabled=false</c>
    /// registers the handlers but runs no consumer (Testing).
    /// </summary>
    public static IServiceCollection AddWalletConsumers(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var bus = services.AddEventBus(bus => bus
            .AddInbox<WalletDbContext>()
            .AddHandlersFromAssembly(typeof(WalletTopics).Assembly));

        if (configuration.GetValue(ConsumerSettings.EnabledKey, defaultValue: true))
        {
            bus.AddKafkaConsumer(consumer => ConsumerSettings.Apply(configuration, consumer));
        }

        return services;
    }
}
