using Mehedi.EventBus;
using Mehedi.EventBus.Kafka;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Partners.Application.IntegrationEvents;
using Partners.Application.UseCases.BankPayments;
using Partners.Application.UseCases.CardCharges;
using Partners.Domain.BankPayments;
using Partners.Domain.CardCharges;
using Partners.Infrastructure.Messaging;
using Partners.Infrastructure.Persistence;

namespace Partners.Infrastructure;

public static class DependencyInjection
{
    /// <summary>The database connection string's name (<c>ConnectionStrings:PartnersConnection</c>).</summary>
    public const string ConnectionStringName = "PartnersConnection";

    /// <summary>The Kafka bootstrap servers' connection string name (<c>ConnectionStrings:Kafka</c>), as in KYC.</summary>
    public const string KafkaConnectionStringName = "Kafka";

    /// <summary>Settings of the Kafka connection (<see cref="KafkaOptions"/>).</summary>
    public const string KafkaSectionName = "Messaging:Kafka";

    /// <summary>Settings of the outbox relay (<see cref="OutboxOptions"/>; <c>RelayEnabled</c> turns it off).</summary>
    public const string OutboxSectionName = "Messaging:Outbox";

    /// <summary>
    /// Registers Partners' infrastructure: the write store on PostgreSQL (<see cref="PartnersDbContext"/>, the unit of
    /// work, the repositories, the "db" readiness check), the fakes' settings (<c>Partners:Bank</c>,
    /// <c>Partners:CardGateway</c>) and the event bus with Kafka as the transport and the transactional outbox, whose
    /// relay publishes the answers (<c>Messaging:Outbox:RelayEnabled</c>; on in Partners.Worker, which has no API).
    /// </summary>
    /// <exception cref="InvalidOperationException"><c>ConnectionStrings:PartnersConnection</c> is missing.</exception>
    public static IServiceCollection AddPartnersInfrastructureServices(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = configuration.GetConnectionString(ConnectionStringName)
            ?? throw new InvalidOperationException(
                $"Connection string 'ConnectionStrings:{ConnectionStringName}' is not configured.");

        // PostgreSQL through PgBouncer in transaction mode: no session state, and never EnableRetryOnFailure (a retry
        // would re-run the unit of work). Put "No Reset On Close=true;Max Auto Prepare=0" in the connection string.
        services.AddDbContext<PartnersDbContext>(options => options.UseNpgsql(connectionString));
        services.AddScoped<Mehedi.Core.SharedKernel.IUnitOfWork, UnitOfWork>();
        services.AddScoped<ICardChargeRepository, CardChargeRepository>();
        services.AddScoped<IBankPaymentRepository, BankPaymentRepository>();
        services.AddHealthChecks().AddDbContextCheck<PartnersDbContext>("db", tags: ["ready"]);

        services.AddOptions<FakeBankOptions>()
            .Bind(configuration.GetSection(FakeBankOptions.SectionName))
            .Validate(options => options.FailureRate is >= 0 and <= 1 && options.DeclineShare is >= 0 and <= 1,
                "Partners:Bank:FailureRate and DeclineShare must be between 0 and 1.")
            .ValidateOnStart();
        services.AddOptions<CardGatewayOptions>()
            .Bind(configuration.GetSection(CardGatewayOptions.SectionName))
            .Validate(options => options.DeclineRate is >= 0 and <= 1, "Partners:CardGateway:DeclineRate must be between 0 and 1.")
            .ValidateOnStart();

        // Answers: staged in the write transaction (IOutbox), relayed to Kafka.
        services.AddOptions<OutboxOptions>().Bind(configuration.GetSection(OutboxSectionName));
        services.AddEventBus(bus => bus
            .AddEventsFromAssembly(typeof(PartnersTopics).Assembly)
            .AddKafka(options =>
            {
                configuration.GetSection(KafkaSectionName).Bind(options);
                if (string.IsNullOrWhiteSpace(options.BootstrapServers))
                {
                    options.BootstrapServers = configuration.GetConnectionString(KafkaConnectionStringName) ?? string.Empty;
                }
            })
            .AddOutbox<PartnersDbContext>());

        return services;
    }

    /// <summary>
    /// Registers Partners.Worker's consumer: the handlers in Partners.Application behind the idempotent inbox
    /// (outermost filter, same database), and the Kafka consumer group on the topics of <see cref="ConsumerSettings"/>.
    /// Failures are retried with backoff, then dead-lettered to <c>partners.dlq</c>.
    /// <c>Messaging:Consumer:Enabled=false</c> registers the handlers but runs no consumer (Testing).
    /// </summary>
    public static IServiceCollection AddPartnersConsumers(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var bus = services.AddEventBus(bus => bus
            .AddInbox<PartnersDbContext>()
            .AddHandlersFromAssembly(typeof(PartnersTopics).Assembly));

        if (configuration.GetValue(ConsumerSettings.EnabledKey, defaultValue: true))
        {
            bus.AddKafkaConsumer(consumer => ConsumerSettings.Apply(configuration, consumer));
        }

        return services;
    }
}
