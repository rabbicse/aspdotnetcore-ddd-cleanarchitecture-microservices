using KYC.Write.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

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

        return services.AddWriteStore(options => options.UseKycSqlServer(connectionString), config);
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
