using Mehedi.EventBus;
using Mehedi.EventBus.Kafka;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Screening.Application.Idempotency;
using Screening.Application.IntegrationEvents;
using Screening.Application.UseCases.Sanctions.Repositories;
using Screening.Application.UseCases.Screenings.Repositories;
using Screening.Application.UseCases.Screenings.Retention;
using Screening.Domain.Sanctions;
using Screening.Domain.ScreeningChecks;
using Screening.Infrastructure.Messaging;
using Screening.Infrastructure.Persistence;

namespace Screening.Infrastructure;

public static class DependencyInjection
{
    /// <summary>The database connection string's name (<c>ConnectionStrings:ScreeningConnection</c>).</summary>
    public const string ConnectionStringName = "ScreeningConnection";

    /// <summary>The Kafka bootstrap servers' connection string name (<c>ConnectionStrings:Kafka</c>), as in KYC.</summary>
    public const string KafkaConnectionStringName = "Kafka";

    /// <summary>Settings of the Kafka connection (<see cref="KafkaOptions"/>).</summary>
    public const string KafkaSectionName = "Messaging:Kafka";

    /// <summary>Settings of the outbox relay (<see cref="OutboxOptions"/>; <c>RelayEnabled</c> turns it off).</summary>
    public const string OutboxSectionName = "Messaging:Outbox";

    /// <summary>
    /// Registers Screening's infrastructure: the write store on PostgreSQL (<see cref="ScreeningDbContext"/>, the unit of work,
    /// the screening check repository and reader, the "db" readiness check) and the event bus with Kafka as the transport and the transactional outbox, whose relay
    /// publishes the staged events (<c>Messaging:Outbox:RelayEnabled</c>; on in Screening.API, off in Screening.Worker).
    /// </summary>
    /// <exception cref="InvalidOperationException"><c>ConnectionStrings:ScreeningConnection</c> is missing.</exception>
    public static IServiceCollection AddScreeningInfrastructureServices(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = configuration.GetConnectionString(ConnectionStringName)
            ?? throw new InvalidOperationException(
                $"Connection string 'ConnectionStrings:{ConnectionStringName}' is not configured.");

        // PostgreSQL through PgBouncer in transaction mode: no session state, and never EnableRetryOnFailure (a retry
        // would re-run the unit of work). Put "No Reset On Close=true;Max Auto Prepare=0" in the connection string.
        services.AddDbContext<ScreeningDbContext>(options => options.UseNpgsql(connectionString));
        services.AddScoped<Mehedi.Core.SharedKernel.IUnitOfWork, UnitOfWork>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddHealthChecks().AddDbContextCheck<ScreeningDbContext>("db", tags: ["ready"]);

        // Integration events: staged in the write transaction (IOutbox), relayed to Kafka.
        services.AddOptions<OutboxOptions>().Bind(configuration.GetSection(OutboxSectionName));
        services.AddEventBus(bus => bus
            .AddEventsFromAssembly(typeof(ScreeningTopics).Assembly)
            .AddKafka(options =>
            {
                configuration.GetSection(KafkaSectionName).Bind(options);
                if (string.IsNullOrWhiteSpace(options.BootstrapServers))
                {
                    options.BootstrapServers = configuration.GetConnectionString(KafkaConnectionStringName) ?? string.Empty;
                }
            })
            .AddOutbox<ScreeningDbContext>());

        // The screening checks: the aggregate's repository (write side) and the reader behind the API (read side).
        services.AddScoped<ScreeningCheckRepository>();
        services.AddScoped<IScreeningCheckRepository>(provider => provider.GetRequiredService<ScreeningCheckRepository>());
        services.AddScoped<IScreeningCheckReader>(provider => provider.GetRequiredService<ScreeningCheckRepository>());

        // The sanctions list (source of truth; replicated to the search index by Debezium): the aggregate's repository
        // and the reader (lists, fingerprint), one class as for the checks; and Idempotency-Keys.
        services.AddScoped<SanctionsEntryRepository>();
        services.AddScoped<ISanctionsEntryRepository>(provider => provider.GetRequiredService<SanctionsEntryRepository>());
        services.AddScoped<ISanctionsEntryReader>(provider => provider.GetRequiredService<SanctionsEntryRepository>());
        services.AddScoped<IIdempotencyStore, EfIdempotencyStore>();
        return services;
    }

    /// <summary>
    /// Runs <see cref="IdempotencyKeyCleanupService"/> in this host (Screening.API) unless
    /// <c>Idempotency:Cleanup:Enabled</c> is false (Testing).
    /// </summary>
    public static IServiceCollection AddIdempotencyKeyCleanup(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        if (configuration.GetValue($"{IdempotencyOptions.SectionName}:Cleanup:Enabled", defaultValue: true))
        {
            services.AddHostedService<IdempotencyKeyCleanupService>();
        }

        return services;
    }

    /// <summary>
    /// Runs <see cref="ScreenedNamePurgeService"/> in this host (Screening.API) unless <c>NameRetention:Enabled</c> is
    /// false (Testing): the 30-day erasure of screened names (<see cref="NameRetentionOptions"/>). The settings are
    /// checked at startup, so a zero retention or interval fails the host instead of every run.
    /// </summary>
    public static IServiceCollection AddScreenedNamePurge(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var settings = services.AddOptions<NameRetentionOptions>()
            .Bind(configuration.GetSection(NameRetentionOptions.SectionName))
            .Validate(options => options.Retention > TimeSpan.Zero, "NameRetention:Retention must be positive.")
            .Validate(options => options.Interval > TimeSpan.Zero, "NameRetention:Interval must be positive.")
            .Validate(options => options.BatchSize > 0, "NameRetention:BatchSize must be positive.");

        if (configuration.GetValue($"{NameRetentionOptions.SectionName}:Enabled", defaultValue: true))
        {
            settings.ValidateOnStart();
            services.AddHostedService<ScreenedNamePurgeService>();
        }

        return services;
    }

    /// <summary>
    /// Registers Screening.Worker's consumer: the handlers in Screening.Application behind the idempotent inbox (outermost
    /// filter, same database), and the Kafka consumer group on the topics of <see cref="ConsumerSettings"/>. Failures
    /// are retried with backoff, then dead-lettered to <c>screening.dlq</c>. <c>Messaging:Consumer:Enabled=false</c>
    /// registers the handlers but runs no consumer (Testing).
    /// </summary>
    public static IServiceCollection AddScreeningConsumers(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var bus = services.AddEventBus(bus => bus
            .AddInbox<ScreeningDbContext>()
            .AddHandlersFromAssembly(typeof(ScreeningTopics).Assembly));

        if (configuration.GetValue(ConsumerSettings.EnabledKey, defaultValue: true))
        {
            bus.AddKafkaConsumer(consumer => ConsumerSettings.Apply(configuration, consumer));
        }

        return services;
    }
}
