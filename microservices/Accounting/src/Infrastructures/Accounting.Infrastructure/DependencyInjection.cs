using Accounting.Application.IntegrationEvents;
using Accounting.Application.UseCases.Reports;
using Accounting.Domain.Journal;
using Accounting.Domain.Settlements;
using Accounting.Infrastructure.Messaging;
using Accounting.Infrastructure.Persistence;
using Mehedi.EventBus;
using Mehedi.EventBus.Kafka;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Accounting.Infrastructure;

public static class DependencyInjection
{
    /// <summary>The database connection string's name (<c>ConnectionStrings:AccountingConnection</c>).</summary>
    public const string ConnectionStringName = "AccountingConnection";

    /// <summary>The Kafka bootstrap servers' connection string name (<c>ConnectionStrings:Kafka</c>), as in KYC.</summary>
    public const string KafkaConnectionStringName = "Kafka";

    /// <summary>Settings of the Kafka connection (<see cref="KafkaOptions"/>).</summary>
    public const string KafkaSectionName = "Messaging:Kafka";

    /// <summary>
    /// Registers Accounting's infrastructure: the ledger on PostgreSQL (<see cref="AccountingDbContext"/>, the
    /// repositories, the queries, the unit of work and the "db" readiness check) and the event bus with Kafka as the
    /// transport (the consumer uses the producer only to dead-letter). Accounting publishes nothing: no outbox.
    /// </summary>
    /// <exception cref="InvalidOperationException"><c>ConnectionStrings:AccountingConnection</c> is missing.</exception>
    public static IServiceCollection AddAccountingInfrastructureServices(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = configuration.GetConnectionString(ConnectionStringName)
            ?? throw new InvalidOperationException(
                $"Connection string 'ConnectionStrings:{ConnectionStringName}' is not configured.");

        // PostgreSQL through PgBouncer in transaction mode: no session state, and never EnableRetryOnFailure (a retry
        // would re-run the unit of work). Put "No Reset On Close=true;Max Auto Prepare=0" in the connection string.
        services.AddDbContext<AccountingDbContext>(options => options.UseNpgsql(connectionString));
        services.AddScoped<Mehedi.Core.SharedKernel.IUnitOfWork, UnitOfWork>();
        services.AddScoped<IJournalRepository, JournalRepository>();
        services.AddScoped<ISettlementRepository, SettlementRepository>();
        services.AddScoped<IAccountingQueries, AccountingQueries>();
        services.AddHealthChecks().AddDbContextCheck<AccountingDbContext>("db", tags: ["ready"]);

        services.AddEventBus(bus => bus
            .AddEventsFromAssembly(typeof(AccountingTopics).Assembly)
            .AddKafka(options =>
            {
                configuration.GetSection(KafkaSectionName).Bind(options);
                if (string.IsNullOrWhiteSpace(options.BootstrapServers))
                {
                    options.BootstrapServers = configuration.GetConnectionString(KafkaConnectionStringName) ?? string.Empty;
                }
            }));

        return services;
    }

    /// <summary>
    /// Registers Accounting.Worker's consumer: the handlers in Accounting.Application behind the idempotent inbox
    /// (outermost filter, same database), and the Kafka consumer group on the topics of <see cref="ConsumerSettings"/>.
    /// Failures are retried with backoff, then dead-lettered to <c>accounting.dlq</c>.
    /// <c>Messaging:Consumer:Enabled=false</c> registers the handlers but runs no consumer (Testing).
    /// </summary>
    public static IServiceCollection AddAccountingConsumers(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var bus = services.AddEventBus(bus => bus
            .AddInbox<AccountingDbContext>()
            .AddHandlersFromAssembly(typeof(AccountingTopics).Assembly));

        if (configuration.GetValue(ConsumerSettings.EnabledKey, defaultValue: true))
        {
            bus.AddKafkaConsumer(consumer => ConsumerSettings.Apply(configuration, consumer));
        }

        return services;
    }
}
