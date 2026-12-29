using Mehedi.EventBus;
using Mehedi.EventBus.Kafka;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wallet.Application.Abstractions;
using Wallet.Application.Abstractions.Activity;
using Wallet.Application.Abstractions.ReadConsistency;
using Wallet.Application.Idempotency;
using Wallet.Application.IntegrationEvents;
using Wallet.Application.Sagas;
using Wallet.Application.Sharding;
using Wallet.Domain.Customers;
using Wallet.Domain.Ledger;
using Wallet.Domain.TopUps;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;
using Wallet.Domain.Withdrawals;
using Wallet.Infrastructure.Activity;
using Wallet.Infrastructure.Messaging;
using Wallet.Infrastructure.Monitoring;
using Wallet.Infrastructure.Persistence;
using Wallet.Infrastructure.Persistence.Reads;
using Wallet.Infrastructure.Sagas;
using Wallet.Infrastructure.Sharding;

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

        // The shard map (Wallet:Sharding; one physical shard, "wallet", on WalletConnection when not set) and the scope's
        // shard session, whose connections the contexts use: a scope is routed to its shard (a request by its ids, a
        // message by its key, a sweep shard by shard) before it first touches the database.
        var shards = ShardMap.FromConfiguration(configuration, ConnectionStringName, ReadConnectionStringName);
        services.AddSingleton(new ShardMapSource(shards));
        services.AddShardSessions();
        services.AddOptions<ShardingOptions>().Bind(configuration.GetSection(ShardingOptions.SectionName));
        services.AddShardCatalog(configuration);

        // PostgreSQL through PgBouncer in transaction mode: no session state, and never EnableRetryOnFailure (a retry
        // would re-run the unit of work). Put "No Reset On Close=true;Max Auto Prepare=0" in the connection string.
        // The context gets the scope's connection, which holds the shard's connection string.
        services.AddDbContext<WalletDbContext>((provider, options) =>
            options.UseNpgsql(provider.GetRequiredService<ShardSession>().WriteConnection));
        services.AddScoped<Mehedi.Core.SharedKernel.IUnitOfWork, UnitOfWork>();
        // Readiness: a shard answers (one down leaves the replica ready, degraded; /health/shards names each).
        services.AddHealthChecks().AddCheck<ShardsHealthCheck>("db", tags: ["ready"]);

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

        // One relay per physical shard, each on its shard's outbox (the library's relay, on a scope factory pinned to
        // the shard); Messaging:Outbox:RelayEnabled still turns them all off.
        foreach (var relay in services.Where(descriptor => descriptor.ServiceType == typeof(IHostedService)
                                                             && descriptor.ImplementationType == typeof(OutboxRelay<WalletDbContext>)).ToList())
        {
            services.Remove(relay);
        }

        foreach (var shard in shards.Shards)
        {
            services.AddSingleton<IHostedService>(provider => ShardOutboxRelays.Create(provider, shard));
        }

        services.AddWalletRepositories();
        services.AddWalletReadSide(configuration, shards, connectionString);
        services.AddWalletActivity(configuration);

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
        services.AddShardOutageTolerance(configuration); // one shard down: 503 or a standby read, consumers wait, still ready
        return services;
    }

    /// <summary>
    /// The query side on the read connection, and read-your-writes (docs/wallet/README.md, "Reads from the standby").
    /// With <c>ConnectionStrings:WalletReadConnection</c> the queries read a read-only <see cref="WalletDbContext"/>
    /// on it (keyed <see cref="ReadOnlyWalletContext.ServiceKey"/>), unless this request's wait for the standby fell
    /// back to the primary (<see cref="ReadRoute"/>), and a single-row read the standby does not have is asked again on
    /// the primary (<see cref="StandbyMissFallback"/>); without it they read the write context, as before.
    /// </summary>
    private static void AddWalletReadSide(
        this IServiceCollection services, IConfiguration configuration, ShardMap shards, string writeConnectionString)
    {
        var replica = ReadReplica.ForShards(shards);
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

        // Same PgBouncer rules as the write side (transaction mode: no session state, no EnableRetryOnFailure). The
        // read context gets the scope's read connection: the standby of the scope's shard (its primary if it has none).
        services.AddKeyedScoped<DbContextOptions<WalletDbContext>>(ReadOnlyWalletContext.ServiceKey, (provider, _) =>
            new DbContextOptionsBuilder<WalletDbContext>()
                .UseNpgsql(provider.GetRequiredService<ShardSession>().ReadConnection)
                .UseLoggerFactory(provider.GetRequiredService<ILoggerFactory>())
                .AsReadOnly()
                .Options);
        services.AddKeyedScoped<WalletDbContext>(ReadOnlyWalletContext.ServiceKey, (provider, key) =>
            new WalletDbContext(provider.GetRequiredKeyedService<DbContextOptions<WalletDbContext>>(key), provider.GetRequiredService<ShardSession>()));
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
    /// The activity feed (docs/wallet/README.md, "Activity feed"): with <c>WalletActivity:Enabled=true</c> the store on
    /// ScyllaDB (one driver session per process, connected on first use), otherwise a store that is turned off, so the
    /// endpoint answers 503 and nothing else changes.
    /// </summary>
    private static void AddWalletActivity(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<WalletActivityOptions>()
            .Bind(configuration.GetSection(WalletActivityOptions.SectionName))
            .Validate(options => !options.Enabled || (!string.IsNullOrWhiteSpace(options.Keyspace)
                                                      && !string.IsNullOrWhiteSpace(options.LocalDatacenter)
                                                      && options.Port is > 0 and < 65536),
                "WalletActivity:Keyspace and LocalDatacenter must be set and Port valid.")
            .Validate(options => options.ConnectTimeout > TimeSpan.Zero && options.ReadTimeout > TimeSpan.Zero
                                 && options.SpeculativeDelay >= TimeSpan.Zero && options.SpeculativeExecutions >= 0,
                "WalletActivity:ConnectTimeout and ReadTimeout must be positive, the speculative settings not negative.")
            .Validate(options => options.Consumer.MaxAttempts >= 1 && options.Consumer.UnavailableBackoff > TimeSpan.Zero
                                 && options.Consumer.MaxUnavailableBackoff >= options.Consumer.UnavailableBackoff
                                 && !string.IsNullOrWhiteSpace(options.Consumer.GroupId),
                "WalletActivity:Consumer needs a GroupId, MaxAttempts >= 1 and positive backoffs (max >= first).")
            .ValidateOnStart();
        services.AddMetrics();
        services.TryAddSingleton<WalletActivityMetrics>();

        if (IsActivityEnabled(configuration))
        {
            services.TryAddSingleton<ScyllaSession>();
            services.TryAddSingleton<IWalletActivityStore, ScyllaWalletActivityStore>();
        }
        else
        {
            services.TryAddSingleton<IWalletActivityStore, DisabledWalletActivityStore>();
        }
    }

    private static bool IsActivityEnabled(IConfiguration configuration) =>
        configuration.GetValue($"{WalletActivityOptions.SectionName}:Enabled", defaultValue: false);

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
    /// <c>Sagas:TopUpResendSweep:Enabled=false</c>), the settling transfers' credit re-ask
    /// (<see cref="TransferCreditResendService"/>, unless <c>Sagas:TransferCreditResendSweep:Enabled=false</c>), and the
    /// stuck top-up / withdrawal metrics and the clearing reconciliation (<see cref="PendingSagaMonitor"/> and
    /// <see cref="ClearingReconciliationMonitor"/> on the <c>Wallet</c> meter, unless <c>Sagas:Monitoring:Enabled=false</c>).
    /// All are registered as singletons either way, so tests can drive them by hand.
    /// </summary>
    public static IServiceCollection AddWalletSagaSupervision(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddMetrics();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<IPendingSagaStatisticsReader, PendingSagaStatisticsReader>();
        services.TryAddScoped<IClearingReconciliationReader, ClearingReconciliationReader>();
        services.TryAddSingleton<TransferTimeoutService>();
        services.TryAddSingleton<TopUpResendService>();
        services.TryAddSingleton<TransferCreditResendService>();
        services.TryAddSingleton<PendingSagaMonitor>();
        services.TryAddSingleton<ClearingReconciliationMonitor>();

        if (configuration.GetValue($"{SagaOptions.SectionName}:TimeoutSweep:Enabled", defaultValue: true))
        {
            services.AddHostedService(provider => provider.GetRequiredService<TransferTimeoutService>());
        }

        if (configuration.GetValue($"{SagaOptions.SectionName}:TopUpResendSweep:Enabled", defaultValue: true))
        {
            services.AddHostedService(provider => provider.GetRequiredService<TopUpResendService>());
        }

        if (configuration.GetValue($"{SagaOptions.SectionName}:TransferCreditResendSweep:Enabled", defaultValue: true))
        {
            services.AddHostedService(provider => provider.GetRequiredService<TransferCreditResendService>());
        }

        if (configuration.GetValue($"{SagaOptions.SectionName}:Monitoring:Enabled", defaultValue: true))
        {
            services.AddHostedService(provider => provider.GetRequiredService<PendingSagaMonitor>());
            services.AddHostedService(provider => provider.GetRequiredService<ClearingReconciliationMonitor>());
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
        services.AddScoped<ITransferReceiptRepository, TransferReceiptRepository>();
        services.AddScoped<ITopUpRepository, TopUpRepository>();
        services.AddScoped<IWithdrawalRepository, WithdrawalRepository>();
        services.AddScoped<ILedger, EfLedger>();
        services.AddScoped<IIdempotencyStore, EfIdempotencyStore>();

        // One database unless AddWalletInfrastructureServices registered the configured shard map first.
        services.TryAddSingleton(_ => new ShardMapSource(ShardMap.OneShard(connectionString: null)));
        services.TryAddSingleton<ILegacyIdLocator>(NoLegacyIdLocator.Instance);
        services.AddShardSessions();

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

        // Filters run in registration order: the shard routing first (from the message key), then the inbox, which
        // looks the event up and records it in the shard's transaction.
        var bus = services.AddEventBus(bus => bus
            .AddConsumeFilter<ShardRoutingFilter>()
            .AddInbox<WalletDbContext>()
            .AddHandlersFromAssembly(typeof(WalletTopics).Assembly));

        if (configuration.GetValue(ConsumerSettings.EnabledKey, defaultValue: true))
        {
            bus.AddKafkaConsumer(consumer => ConsumerSettings.Apply(configuration, consumer));
            if (IsActivityEnabled(configuration))
            {
                services.AddWalletActivityProjection(configuration);
            }
        }

        return services;
    }

    /// <summary>
    /// The activity feed's projection: a second Kafka consumer group (<c>WalletActivity:Consumer:GroupId</c>, default
    /// <c>wallet-activity</c>) on <c>wallet.events</c>, dispatching to <see cref="WalletActivityConsumer"/> instead of the
    /// service's dispatcher, so it runs without the inbox (its upserts are idempotent). Dead letters go to
    /// <c>wallet.dlq</c> like the other group's (the <c>dlq-consumer</c> header tells them apart).
    /// </summary>
    private static void AddWalletActivityProjection(this IServiceCollection services, IConfiguration configuration)
    {
        var settings = new WalletActivityOptions();
        configuration.GetSection(WalletActivityOptions.SectionName).Bind(settings);
        var consumer = new KafkaConsumerOptions
        {
            GroupId = settings.Consumer.GroupId,
            Topics = [WalletTopics.WalletEvents],
            DeadLetterTopic = WalletTopics.DeadLetter,
            MaxAttempts = settings.Consumer.MaxAttempts,
        };

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<WalletActivityConsumer>();
        services.AddSingleton<IHostedService>(provider => new KafkaConsumerService(
            provider.GetRequiredService<IOptions<KafkaOptions>>().Value,
            consumer,
            provider.GetRequiredService<WalletActivityConsumer>(),
            provider.GetRequiredService<IEventProducer>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<KafkaConsumerService>>()));
    }

    /// <summary>
    /// The shard map catalog (<c>Wallet:Sharding:Catalog</c>, S3): on (the default), the map in force follows the
    /// catalog in the legacy shard's database (<see cref="ShardMapWatcher"/>, hosted, and read once before the host
    /// serves: <see cref="LoadShardMapAsync"/>) and ids from before sharding are looked up where a move took them;
    /// off, the configured map is in force for good and those ids stay on the legacy shard.
    /// </summary>
    private static void AddShardCatalog(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection($"{ShardMapOptions.SectionName}:Catalog");
        services.AddOptions<ShardCatalogOptions>()
            .Bind(section)
            .Validate(options => options.PollInterval > TimeSpan.Zero && options.FrozenWait > TimeSpan.Zero,
                "Wallet:Sharding:Catalog:PollInterval and FrozenWait must be positive.")
            .ValidateOnStart();
        if (!section.GetValue(nameof(ShardCatalogOptions.Enabled), defaultValue: true))
        {
            services.TryAddSingleton<ILegacyIdLocator>(NoLegacyIdLocator.Instance);
            return;
        }

        services.TryAddSingleton<ShardCatalog>();
        services.RemoveAll<ILegacyIdLocator>();
        services.AddSingleton<ILegacyIdLocator, CatalogLegacyIdLocator>();
        services.TryAddSingleton<ShardMapWatcher>();
        services.AddHostedService(provider => provider.GetRequiredService<ShardMapWatcher>());
    }

    /// <summary>
    /// Puts the catalog's shard map in force before the host serves requests or consumes messages (Wallet.API and
    /// Wallet.Worker call it after the migrations): a replica that starts after a move must not route by the configured
    /// map. Nothing to do when the catalog is off.
    /// </summary>
    public static async Task LoadShardMapAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.GetService<ShardMapWatcher>() is { } watcher)
        {
            await watcher.LoadAsync(TimeSpan.FromSeconds(60), cancellationToken).ConfigureAwait(false);
        }
    }

    // The scope's shard session, as the application's routing port, and its map as the topology port. Idempotent.
    private static void AddShardSessions(this IServiceCollection services)
    {
        services.TryAddScoped(provider => new ShardSession(
            provider.GetRequiredService<ShardMapSource>(), provider.GetService<ILegacyIdLocator>() ?? NoLegacyIdLocator.Instance));
        services.TryAddScoped(provider => provider.GetRequiredService<ShardSession>().Map);
        services.RemoveAll<IShardScope>();
        services.RemoveAll<IShardTopology>();
        services.AddScoped<IShardScope>(provider => provider.GetRequiredService<ShardSession>());
        services.AddScoped<IShardTopology, SessionTopology>();
        services.RemoveAll<IWalletDirectory>();
        services.AddScoped<IWalletDirectory, ShardedWalletDirectory>();
        services.RemoveAll<IWalletOwnerLookup>();
        services.AddScoped<IWalletOwnerLookup, ShardedWalletOwnerLookup>();
    }
}
