using Mehedi.EventBus;
using Mehedi.EventBus.Kafka;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Payout.Application.Abstractions.Bank;
using Payout.Application.IntegrationEvents;
using Payout.Application.UseCases.Payouts.Monitoring;
using Payout.Application.UseCases.Payouts.Processing;
using Payout.Application.UseCases.Payouts.Queries;
using Payout.Domain.Payouts;
using Payout.Infrastructure.Bank;
using Payout.Infrastructure.Messaging;
using Payout.Infrastructure.Monitoring;
using Payout.Infrastructure.Persistence;
using Payout.Infrastructure.Processing;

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
        services.AddScoped<IPayoutRepository, PayoutRepository>();
        services.AddScoped<IPayoutQueries, PayoutQueries>();
        services.AddScoped<IPayoutClaimStore, PayoutClaimStore>();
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

        return services;
    }

    /// <summary>
    /// Registers Payout.Worker's durable payout processor (<see cref="PayoutProcessor"/>, settings
    /// <c>Payout:Processor</c>) and the bank it calls: the <see cref="FakeBank"/> (<c>Payout:FakeBank</c>), which fails
    /// about one call in five. <c>Payout:Processor:Enabled=false</c> registers everything but runs no processor
    /// (Testing, where tests drive <see cref="PayoutProcessor.ProcessDueAsync"/> themselves).
    /// </summary>
    public static IServiceCollection AddPayoutProcessor(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<PayoutProcessingOptions>()
            .Bind(configuration.GetSection(PayoutProcessingOptions.SectionName))
            .Validate(options => options.MaxAttempts >= 1, "Payout:Processor:MaxAttempts must be at least 1.")
            .Validate(options => options.BaseDelay > TimeSpan.Zero && options.MaxDelay >= options.BaseDelay,
                "Payout:Processor:BaseDelay must be positive and MaxDelay at least BaseDelay.")
            .Validate(options => options.Jitter is >= 0 and <= 1, "Payout:Processor:Jitter must be between 0 and 1.")
            .Validate(options => options.BatchSize >= 1, "Payout:Processor:BatchSize must be at least 1.")
            .Validate(options => options.BankTimeout > TimeSpan.Zero && options.Lease > options.BankTimeout * 2,
                "Payout:Processor:Lease must be more than twice the BankTimeout (it covers the call and both saves).")
            .ValidateOnStart();
        services.AddOptions<FakeBankOptions>()
            .Bind(configuration.GetSection(FakeBankOptions.SectionName))
            .Validate(options => options.FailureRate is >= 0 and <= 1 && options.DeclineShare is >= 0 and <= 1,
                "Payout:FakeBank:FailureRate and DeclineShare must be between 0 and 1.")
            .ValidateOnStart();

        // The fake bank keeps its idempotency memory in the database (fake_bank.payments), written in scopes of its own.
        services.TryAddSingleton<FakeBankLedger>();
        services.TryAddSingleton<IBankClient, FakeBank>();

        // One attempt of one claimed payout, run per payout in a scope of its own.
        services.TryAddSingleton<JitterSource>();
        services.TryAddScoped<PayoutAttemptRunner>();
        services.TryAddSingleton<PayoutProcessor>();

        if (configuration.GetValue($"{PayoutProcessingOptions.SectionName}:Enabled", defaultValue: true))
        {
            services.AddHostedService(provider => provider.GetRequiredService<PayoutProcessor>());
        }

        return services;
    }

    /// <summary>
    /// Registers Payout.Worker's stuck-payout metrics (<see cref="PendingPayoutMonitor"/>, settings
    /// <c>Payout:Monitoring</c>): a count of the pending payouts every <c>Interval</c>, reported as gauges on the
    /// <c>Payout</c> meter. <c>Payout:Monitoring:Enabled=false</c> registers the reader and the monitor but runs no count
    /// (Testing, where tests call <see cref="PendingPayoutMonitor.RefreshAsync"/> themselves).
    /// </summary>
    public static IServiceCollection AddPayoutMonitoring(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<PayoutMonitoringOptions>()
            .Bind(configuration.GetSection(PayoutMonitoringOptions.SectionName))
            .Validate(options => options.StuckAfter > TimeSpan.Zero, "Payout:Monitoring:StuckAfter must be positive.")
            .Validate(options => options.Interval > TimeSpan.Zero, "Payout:Monitoring:Interval must be positive.")
            .ValidateOnStart();

        services.AddMetrics();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<IPendingPayoutStatisticsReader, PendingPayoutStatisticsReader>();
        services.TryAddSingleton<PendingPayoutMonitor>();

        if (configuration.GetValue($"{PayoutMonitoringOptions.SectionName}:Enabled", defaultValue: true))
        {
            services.AddHostedService(provider => provider.GetRequiredService<PendingPayoutMonitor>());
        }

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
