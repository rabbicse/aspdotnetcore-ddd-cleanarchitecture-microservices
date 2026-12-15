using KYC.Application.Abstractions.Jobs;
using KYC.BackgroundJobs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace KYC.BackgroundJobs.Infrastructure;

/// <summary>The job database's connection pool, kept apart from any other Npgsql data source in the process.</summary>
internal sealed class JobsDatabase(NpgsqlDataSource dataSource) : IAsyncDisposable, IDisposable
{
    public NpgsqlDataSource DataSource { get; } = dataSource;

    public ValueTask DisposeAsync() => DataSource.DisposeAsync();

    public void Dispose() => DataSource.Dispose();
}

public static class DependencyInjection
{
    /// <summary>Name of the connection string: PostgreSQL, directly (not through PgBouncer, because LISTEN needs a session).</summary>
    public const string ConnectionStringName = "JobsConnection";

    /// <summary>
    /// Registers the job store (<see cref="IJobScheduler"/>, <see cref="IJobStatusReader"/>), its EF Core context
    /// (<see cref="JobsDbContext"/>, for migrations and health checks) and the worker hosted service. Job handlers are
    /// registered by the layers that own them, with <c>AddJobHandler</c>.
    /// </summary>
    public static IServiceCollection AddBackgroundJobsInfrastructureServices(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Connection string 'ConnectionStrings:{ConnectionStringName}' is not configured.");
        }

        services.TryAddSingleton(TimeProvider.System);

        services.AddOptions<BackgroundJobOptions>()
            .Bind(configuration.GetSection(BackgroundJobOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(options =>
            {
                options.Validate();
                return true;
            })
            .ValidateOnStart();

        // Opened lazily: nothing connects until a job is queued or read, or a worker starts.
        services.AddSingleton(_ => new JobsDatabase(new NpgsqlDataSourceBuilder(connectionString)
        {
            ConnectionStringBuilder = { ApplicationName = "kyc-jobs" }
        }.Build()));

        services.AddPooledDbContextFactory<JobsDbContext>((provider, options) =>
            ConfigureNpgsql(options, provider.GetRequiredService<JobsDatabase>().DataSource));
        services.TryAddScoped(provider =>
            provider.GetRequiredService<IDbContextFactory<JobsDbContext>>().CreateDbContext());

        services.AddSingleton(provider => new JobTypeRegistry(provider.GetServices<JobHandlerDescriptor>()));
        services.AddSingleton<IJobStore, PostgresJobStore>();
        services.AddSingleton<PostgresJobScheduler>();
        services.AddSingleton<IJobScheduler>(provider => provider.GetRequiredService<PostgresJobScheduler>());
        services.AddSingleton<IJobStatusReader>(provider => provider.GetRequiredService<PostgresJobScheduler>());

        services.AddSingleton<JobExecutor>();
        // Does nothing when BackgroundJobs:Enabled is false (jobs can still be queued and read).
        services.AddHostedService<JobWorker>();

        return services;
    }

    /// <summary>Applies the job store's migrations (creates the <c>jobs</c> schema on first run).</summary>
    public static async Task MigrateJobsDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);

        var factory = services.GetRequiredService<IDbContextFactory<JobsDbContext>>();
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        await context.Database.MigrateAsync(cancellationToken);
    }

    internal static void ConfigureNpgsql(DbContextOptionsBuilder options, NpgsqlDataSource dataSource) =>
        options.UseNpgsql(dataSource, ConfigureProvider);

    internal static void ConfigureNpgsql(DbContextOptionsBuilder options, string connectionString) =>
        options.UseNpgsql(connectionString, ConfigureProvider);

    private static void ConfigureProvider(Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure.NpgsqlDbContextOptionsBuilder npgsql) =>
        npgsql.MigrationsHistoryTable(JobsDbContext.MigrationsHistoryTable, JobsDbContext.Schema)
            .MigrationsAssembly(typeof(JobsDbContext).Assembly.GetName().Name);
}
