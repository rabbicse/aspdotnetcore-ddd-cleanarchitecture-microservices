using KYC.Write.Infrastructure;
using KYC.Write.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace KYC.Write.MsSql.Infrastructure;

/// <summary>
/// Dependency injection for the write side on SQL Server.
/// </summary>
public static class DependencyInjection
{
    public const string ConnectionStringName = "SqlConnection";

    /// <summary>
    /// Registers the write side (see <see cref="Write.Infrastructure.DependencyInjection.AddWriteStore"/>) on SQL Server.
    /// </summary>
    /// <exception cref="InvalidOperationException">The <c>ConnectionStrings:SqlConnection</c> setting is missing.</exception>
    public static IServiceCollection AddSqlServerWriteInfrastructureServices(this IServiceCollection services, IConfiguration config)
    {
        var connectionString = config.GetConnectionString(ConnectionStringName)
            ?? throw new InvalidOperationException(
                $"Connection string 'ConnectionStrings:{ConnectionStringName}' is not configured.");

        // Recognises the unique owner index's violation (one customer per user) by this provider's error codes.
        return services.AddWriteStore(options => options.UseKycSqlServer(connectionString))
            .Replace(ServiceDescriptor.Singleton<IUniqueViolationDetector, SqlServerUniqueViolationDetector>());
    }

    /// <summary>
    /// Points <paramref name="options"/> at SQL Server, with the migrations of this assembly.
    /// </summary>
    /// <remarks>No <c>EnableRetryOnFailure()</c>: see <see cref="Write.Infrastructure.DependencyInjection.AddWriteStore"/>.</remarks>
    public static DbContextOptionsBuilder UseKycSqlServer(this DbContextOptionsBuilder options, string connectionString) =>
        options.UseSqlServer(
            connectionString,
            sql => sql.MigrationsAssembly(typeof(DependencyInjection).Assembly.GetName().Name));
}
