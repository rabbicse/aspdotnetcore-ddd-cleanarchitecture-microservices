using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using KYC.Write.Infrastructure;
using KYC.Write.MsSql.Infrastructure;
using KYC.Write.Postgres.Infrastructure;

namespace KYC.Hosting;

/// <summary>Chooses the write side's database from the <c>Database:Provider</c> setting.</summary>
public static class WriteStoreRegistration
{
    public const string ProviderKey = "Database:Provider";

    /// <summary>
    /// Registers the write side on PostgreSQL (<c>Database:Provider=Postgres</c>, the default; connection string
    /// <c>ConnectionStrings:PostgresConnection</c>) or SQL Server (<c>Database:Provider=SqlServer</c>; connection string
    /// <c>ConnectionStrings:SqlConnection</c>).
    /// </summary>
    /// <exception cref="InvalidOperationException">The provider is unknown, or its connection string is missing.</exception>
    public static IServiceCollection AddWriteInfrastructureServices(this IServiceCollection services, IConfiguration config) =>
        GetWriteDatabaseProvider(config) switch
        {
            WriteDatabaseProvider.SqlServer => services.AddSqlServerWriteInfrastructureServices(config),
            _ => services.AddPostgresWriteInfrastructureServices(config),
        };

    /// <summary>Reads <c>Database:Provider</c>; <see cref="WriteDatabaseProvider.Postgres"/> when it is not set.</summary>
    public static WriteDatabaseProvider GetWriteDatabaseProvider(IConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var value = config[ProviderKey];
        if (string.IsNullOrWhiteSpace(value))
        {
            return WriteDatabaseProvider.Postgres;
        }

        return Enum.TryParse<WriteDatabaseProvider>(value, ignoreCase: true, out var provider)
               && Enum.IsDefined(provider)
            ? provider
            : throw new InvalidOperationException(
                $"'{ProviderKey}' is '{value}'; use one of: {string.Join(", ", Enum.GetNames<WriteDatabaseProvider>())}.");
    }
}
