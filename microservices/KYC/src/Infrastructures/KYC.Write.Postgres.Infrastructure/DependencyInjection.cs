using KYC.Write.Infrastructure;
using KYC.Write.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace KYC.Write.Postgres.Infrastructure;

/// <summary>
/// Dependency injection for the write side on PostgreSQL.
/// </summary>
/// <remarks>
/// The connection normally goes through PgBouncer in <em>transaction</em> pooling mode, where consecutive transactions
/// of one client may run on different server connections. The write side keeps no session state (no <c>SET</c>,
/// <c>LISTEN</c>, session advisory locks or temporary tables) and every unit of work is one explicit transaction, so it
/// is safe there. Put these in the connection string (see docs/configuration.md):
/// <list type="bullet">
/// <item><c>No Reset On Close=true</c>: PgBouncer resets server connections itself; Npgsql's <c>DISCARD ALL</c> is wasted.</item>
/// <item><c>Max Auto Prepare=0</c> (the default): no automatic prepared statements, unless PgBouncer 1.21+ tracks them
/// (<c>max_prepared_statements</c> &gt; 0).</item>
/// </list>
/// </remarks>
public static class DependencyInjection
{
    public const string ConnectionStringName = "PostgresConnection";

    /// <summary>
    /// Registers the write side (see <see cref="Write.Infrastructure.DependencyInjection.AddWriteStore"/>) on PostgreSQL.
    /// </summary>
    /// <exception cref="InvalidOperationException">The <c>ConnectionStrings:PostgresConnection</c> setting is missing.</exception>
    public static IServiceCollection AddPostgresWriteInfrastructureServices(this IServiceCollection services, IConfiguration config)
    {
        var connectionString = config.GetConnectionString(ConnectionStringName)
            ?? throw new InvalidOperationException(
                $"Connection string 'ConnectionStrings:{ConnectionStringName}' is not configured.");

        // Recognises the unique owner index's violation (one customer per user) by this provider's error codes.
        return services.AddWriteStore(options => options.UseKycPostgres(connectionString))
            .Replace(ServiceDescriptor.Singleton<IUniqueViolationDetector, PostgresUniqueViolationDetector>());
    }

    /// <summary>
    /// Points <paramref name="options"/> at PostgreSQL, with the migrations of this assembly.
    /// </summary>
    /// <remarks>No <c>EnableRetryOnFailure()</c>: see <see cref="Write.Infrastructure.DependencyInjection.AddWriteStore"/>.</remarks>
    public static DbContextOptionsBuilder UseKycPostgres(this DbContextOptionsBuilder options, string connectionString) =>
        options.UseNpgsql(
            connectionString,
            npgsql => npgsql.MigrationsAssembly(typeof(DependencyInjection).Assembly.GetName().Name));
}
