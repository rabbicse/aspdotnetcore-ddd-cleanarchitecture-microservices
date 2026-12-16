using Mehedi.EventBus;
using Mehedi.EventBus.Kafka;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Payout.Application.IntegrationEvents;
using Payout.Infrastructure.Messaging;
using Payout.Infrastructure.Persistence;

namespace Payout.Infrastructure;

public static class DependencyInjection
{
    /// <summary>The database connection string's name (<c>ConnectionStrings:PayoutConnection</c>).</summary>
    public const string ConnectionStringName = "PayoutConnection";

    /// <summary>The Kafka bootstrap servers' connection string name (<c>ConnectionStrings:Kafka</c>), as in KYC.</summary>
    public const string KafkaConnectionStringName = "Kafka";

    /// <summary>Settings of the Kafka connection (<see cref="KafkaOptions"/>).</summary>
    public const string KafkaSectionName = "Messaging:Kafka";

    /// <summary>Settings of the outbox relay (<see cref="OutboxOptions"/>; <c>RelayEnabled</c> turns it off).</summary>
    public const string OutboxSectionName = "Messaging:Outbox";

    /// <summary>
    /// Registers Payout's infrastructure: the write store on PostgreSQL (<see cref="PayoutDbContext"/>, the unit of work,
    /// the "db" readiness check) and the event bus with Kafka as the transport and the transactional outbox, whose relay
    /// publishes the staged events (<c>Messaging:Outbox:RelayEnabled</c>; on in Payout.API, off in Payout.Worker).
    /// </summary>
    /// <exception cref="InvalidOperationException"><c>ConnectionStrings:PayoutConnection</c> is missing.</exception>
    public static IServiceCollection AddPayoutInfrastructureServices(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = configuration.GetConnectionString(ConnectionStringName)
            ?? throw new InvalidOperationException(
                $"Connection string 'ConnectionStrings:{ConnectionStringName}' is not configured.");

        // PostgreSQL through PgBouncer in transaction mode: no session state, and never EnableRetryOnFailure (a retry
        // would re-run the unit of work). Put "No Reset On Close=true;Max Auto Prepare=0" in the connection string.
        services.AddDbContext<PayoutDbContext>(options => options.UseNpgsql(connectionString));
        services.AddScoped<Mehedi.Core.SharedKernel.IUnitOfWork, UnitOfWork>();
        services.AddHealthChecks().AddDbContextCheck<PayoutDbContext>("db", tags: ["ready"]);

        // Integration events: staged in the write transaction (IOutbox), relayed to Kafka.
        services.AddOptions<OutboxOptions>().Bind(configuration.GetSection(OutboxSectionName));
        services.AddEventBus(bus => bus
            .AddEventsFromAssembly(typeof(PayoutTopics).Assembly)
            .AddKafka(options =>
            {
                configuration.GetSection(KafkaSectionName).Bind(options);
                if (string.IsNullOrWhiteSpace(options.BootstrapServers))
                {
                    options.BootstrapServers = configuration.GetConnectionString(KafkaConnectionStringName) ?? string.Empty;
                }
            })
            .AddOutbox<PayoutDbContext>());

        // TODO(payout): the fake bank client (times out or fails ~1 in 5), retries with exponential backoff (3 attempts)
        //   through a PostgreSQL job store like KYC.BackgroundJobs.Infrastructure (never Hangfire).
        return services;
    }

    /// <summary>
    /// Registers Payout.Worker's consumer: the handlers in Payout.Application behind the idempotent inbox (outermost
    /// filter, same database), and the Kafka consumer group on the topics of <see cref="ConsumerSettings"/>. Failures
    /// are retried with backoff, then dead-lettered to <c>payout.dlq</c>. <c>Messaging:Consumer:Enabled=false</c>
    /// registers the handlers but runs no consumer (Testing).
    /// </summary>
    public static IServiceCollection AddPayoutConsumers(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var bus = services.AddEventBus(bus => bus
            .AddInbox<PayoutDbContext>()
            .AddHandlersFromAssembly(typeof(PayoutTopics).Assembly));

        if (configuration.GetValue(ConsumerSettings.EnabledKey, defaultValue: true))
        {
            bus.AddKafkaConsumer(consumer => ConsumerSettings.Apply(configuration, consumer));
        }

        return services;
    }
}
