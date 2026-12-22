using Mehedi.EventBus;
using Mehedi.EventBus.Kafka;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Wallet.Application.Abstractions;
using Wallet.Application.Abstractions.ReadConsistency;
using Wallet.Application.Idempotency;
using Wallet.Application.IntegrationEvents;
using Wallet.Application.Sagas;
using Wallet.Domain.Customers;
using Wallet.Domain.Ledger;
using Wallet.Domain.TopUps;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;
using Wallet.Domain.Withdrawals;
using Wallet.Infrastructure.Messaging;
using Wallet.Infrastructure.Monitoring;
using Wallet.Infrastructure.Persistence;
using Wallet.Infrastructure.Persistence.Reads;
using Wallet.Infrastructure.Sagas;

namespace Wallet.Infrastructure;

public static class DependencyInjection
{
    /// <summary>The database connection string's name (<c>ConnectionStrings:WalletConnection</c>).</summary>
    public const string ConnectionStringName = "WalletConnection";

    /// <summary>
    /// The optional read connection's name (<c>ConnectionStrings:WalletReadConnection</c>): a streaming standby the
    /// queries read. Without it they read <see cref="ConnectionStringName"/>.
    /// </summary>
    public const string ReadConnectionStringName = "WalletReadConnection";

    /// <summary>The Kafka bootstrap servers' connection string name (<c>ConnectionStrings:Kafka</c>), as in KYC.</summary>
    public const string KafkaConnectionStringName = "Kafka";

    /// <summary>Settings of the Kafka connection (<see cref="KafkaOptions"/>).</summary>
    public const string KafkaSectionName = "Messaging:Kafka";

    /// <summary>Settings of the outbox relay (<see cref="OutboxOptions"/>; <c>RelayEnabled</c> turns it off).</summary>
    public const string OutboxSectionName = "Messaging:Outbox";

    /// <summary>
    /// Registers Wallet's infrastructure: the write store on PostgreSQL (<see cref="WalletDbContext"/>, the unit of work,
    /// the repositories, the ledger, the idempotency keys, the "db" readiness check) and the event bus with Kafka as the
    /// transport and the transactional outbox, whose relay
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

        services.AddWalletRepositories();
        services.AddWalletReadSide(configuration, connectionString);

        // Idempotency keys: lifetime (default 24 h) and their cleanup (Idempotency:*).
        services.AddOptions<IdempotencyOptions>()
            .Bind(configuration.GetSection(IdempotencyOptions.SectionName))
            .Validate(options => options.KeyLifetime > TimeSpan.Zero, "Idempotency:KeyLifetime must be positive.")
            .Validate(options => options.Cleanup.Interval > TimeSpan.Zero && options.Cleanup.BatchSize > 0,
                "Idempotency:Cleanup:Interval and BatchSize must be positive.")
            .ValidateOnStart();

        // Saga timeouts and stuck-saga thresholds (Sagas:*), used by Wallet.Worker's sweep and monitor.
        services.AddOptions<SagaOptions>()
            .Bind(configuration.GetSection(SagaOptions.SectionName))
            .Validate(options => options.TransferTimeout > TimeSpan.Zero, "Sagas:TransferTimeout must be positive.")
            .Validate(options => options.TimeoutSweep.Interval > TimeSpan.Zero && options.TimeoutSweep.BatchSize > 0,
                "Sagas:TimeoutSweep:Interval and BatchSize must be positive.")
            .Validate(options => options.TopUpResendAfter > TimeSpan.Zero && options.TopUpMaxResends >= 0,
                "Sagas:TopUpResendAfter must be positive and Sagas:TopUpMaxResends not negative.")
            .Validate(options => options.TopUpResendSweep.Interval > TimeSpan.Zero && options.TopUpResendSweep.BatchSize > 0,
                "Sagas:TopUpResendSweep:Interval and BatchSize must be positive.")
            .Validate(options => options.Monitoring.Interval > TimeSpan.Zero
                                 && options.Monitoring.TopUpStuckAfter > TimeSpan.Zero
                                 && options.Monitoring.WithdrawalStuckAfter > TimeSpan.Zero,
                "Sagas:Monitoring:Interval, TopUpStuckAfter and WithdrawalStuckAfter must be positive.")
            .ValidateOnStart();
        return services;
    }

    /// <summary>
    /// The query side on the read connection, and read-your-writes (docs/wallet/README.md, "Reads from the standby").
    /// With <c>ConnectionStrings:WalletReadConnection</c> the queries read a read-only <see cref="WalletDbContext"/>
    /// on it (keyed <see cref="ReadOnlyWalletContext.ServiceKey"/>), unless this request's wait for the standby fell
    /// back to the primary (<see cref="ReadRoute"/>), and a single-row read the standby does not have is asked again on
    /// the primary (<see cref="StandbyMissFallback"/>); without it they read the write context, as before.
    /// </summary>
    private static void AddWalletReadSide(this IServiceCollection services, IConfiguration configuration, string writeConnectionString)
    {
        var replica = new ReadReplica(configuration.GetConnectionString(ReadConnectionStringName));
        services.AddSingleton(replica);
        services.AddOptions<ReadConsistencyOptions>()
            .Bind(configuration.GetSection(ReadConsistencyOptions.SectionName))
            .Validate(options => options.WaitTimeout > TimeSpan.Zero && options.WaitTimeout <= ReadConsistencyOptions.MaxWaitTimeout,
                "Wallet:ReadConsistency:WaitTimeout must be positive and at most 2147483647 ms.")
            .ValidateOnStart();
        services.AddMetrics();
        services.TryAddSingleton<ReadConsistencyMetrics>();
        services.TryAddScoped<IReadConsistency, PostgresReadConsistency>();
        services.TryAddScoped<ReadAfterWriteRouter>();

        if (!replica.IsConfigured || replica.ConnectionString == writeConnectionString)
        {
            return; // AddWalletRepositories' read store: the write context
        }

        // Same PgBouncer rules as the write side (transaction mode: no session state, no EnableRetryOnFailure).
        services.AddKeyedSingleton<DbContextOptions<WalletDbContext>>(ReadOnlyWalletContext.ServiceKey, (provider, _) =>
            new DbContextOptionsBuilder<WalletDbContext>()
                .UseNpgsql(replica.ConnectionString)
                .UseLoggerFactory(provider.GetRequiredService<ILoggerFactory>())
                .AsReadOnly()
                .Options);
        services.AddKeyedScoped<WalletDbContext>(ReadOnlyWalletContext.ServiceKey, (provider, key) =>
            new WalletDbContext(provider.GetRequiredKeyedService<DbContextOptions<WalletDbContext>>(key)));
        services.Replace(ServiceDescriptor.Scoped<IWalletReadStore>(provider =>
        {
            var route = provider.GetRequiredService<ReadRoute>();
            return new WalletReadStore(
                () => route.Source == ReadSource.Primary
                    ? provider.GetRequiredService<WalletDbContext>()
                    : provider.GetRequiredKeyedService<WalletDbContext>(ReadOnlyWalletContext.ServiceKey),
                new StandbyMissFallback(
                    route,
                    provider.GetRequiredService<WalletDbContext>,
                    provider.GetRequiredService<ReadConsistencyMetrics>(),
                    provider.GetRequiredService<ILogger<StandbyMissFallback>>()));
        }));
    }

    /// <summary>
    /// Registers the periodic deletion of expired idempotency keys (<see cref="IdempotencyKeyCleanupService"/>) unless
    /// <c>Idempotency:Cleanup:Enabled=false</c>. Wallet.API, which writes the keys, hosts it.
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
    /// Registers Wallet.Worker's saga supervision: the transfer timeout sweep (<see cref="TransferTimeoutService"/>,
    /// unless <c>Sagas:TimeoutSweep:Enabled=false</c>), the top-up re-ask sweep (<see cref="TopUpResendService"/>, unless
    /// <c>Sagas:TopUpResendSweep:Enabled=false</c>) and the stuck top-up / withdrawal metrics
    /// (<see cref="PendingSagaMonitor"/> on the <c>Wallet</c> meter, counted unless <c>Sagas:Monitoring:Enabled=false</c>).
    /// All are registered as singletons either way, so tests can drive them by hand.
    /// </summary>
    public static IServiceCollection AddWalletSagaSupervision(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddMetrics();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<IPendingSagaStatisticsReader, PendingSagaStatisticsReader>();
        services.TryAddSingleton<TransferTimeoutService>();
        services.TryAddSingleton<TopUpResendService>();
        services.TryAddSingleton<PendingSagaMonitor>();

        if (configuration.GetValue($"{SagaOptions.SectionName}:TimeoutSweep:Enabled", defaultValue: true))
        {
            services.AddHostedService(provider => provider.GetRequiredService<TransferTimeoutService>());
        }

        if (configuration.GetValue($"{SagaOptions.SectionName}:TopUpResendSweep:Enabled", defaultValue: true))
        {
            services.AddHostedService(provider => provider.GetRequiredService<TopUpResendService>());
        }

        if (configuration.GetValue($"{SagaOptions.SectionName}:Monitoring:Enabled", defaultValue: true))
        {
            services.AddHostedService(provider => provider.GetRequiredService<PendingSagaMonitor>());
        }

        return services;
    }

    /// <summary>
    /// Registers the ports on the scoped <see cref="WalletDbContext"/> (repositories, the append-only ledger, the
    /// idempotency keys), so one <c>SaveChanges</c> commits them together, and the query side's
    /// <see cref="IWalletReadStore"/> on the same context. Part of
    /// <see cref="AddWalletInfrastructureServices"/>; public for tests that wire the write store by hand.
    /// </summary>
    public static IServiceCollection AddWalletRepositories(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddScoped<IVerifiedCustomerRepository, VerifiedCustomerRepository>();
        services.AddScoped<IWalletRepository, WalletRepository>();
        services.AddScoped<ITransferRepository, TransferRepository>();
        services.AddScoped<ITopUpRepository, TopUpRepository>();
        services.AddScoped<IWithdrawalRepository, WithdrawalRepository>();
        services.AddScoped<ILedger, EfLedger>();
        services.AddScoped<IIdempotencyStore, EfIdempotencyStore>();

        // The query side; AddWalletInfrastructureServices points it at the standby when one is configured.
        services.TryAddScoped<ReadRoute>();
        services.TryAddScoped<IWalletReadStore>(provider =>
            new WalletReadStore(provider.GetRequiredService<WalletDbContext>));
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
