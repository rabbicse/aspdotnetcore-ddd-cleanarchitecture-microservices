using System.Net;
using System.Text.RegularExpressions;
using ClickHouse.Client.ADO;

namespace KYC.Analytics.ClickHouse.Infrastructure.Storage;

/// <summary>
/// Creates ClickHouse connections (HTTP, port 8123) that share one pooled <see cref="HttpClient"/>, and knows the
/// database and fully qualified table name.
/// </summary>
public sealed partial class ClickHouseConnectionFactory : IDisposable
{
    public const string TableName = "kyc_customer_events";

    private readonly HttpClient _httpClient = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    });

    private readonly string _connectionString;
    private readonly string _serverConnectionString;

    /// <exception cref="ArgumentException">The connection string names no database, or one that is not a plain identifier.</exception>
    public ClickHouseConnectionFactory(string connectionString)
    {
        var builder = new ClickHouseConnectionStringBuilder(connectionString);
        Database = string.IsNullOrWhiteSpace(builder.Database) ? "default" : builder.Database;

        // The name is spliced into DDL and queries, so only a plain identifier is accepted.
        if (!IdentifierPattern().IsMatch(Database))
        {
            throw new ArgumentException($"'{Database}' is not a valid ClickHouse database name.", nameof(connectionString));
        }

        _connectionString = builder.ConnectionString;

        // CREATE DATABASE must run on a connection that does not need the database to exist yet.
        builder.Database = "default";
        _serverConnectionString = builder.ConnectionString;
    }

    /// <summary>The analytics database.</summary>
    public string Database { get; }

    /// <summary>The fact table, qualified with its database: <c>db.kyc_customer_events</c>.</summary>
    public string QualifiedTableName => $"{Database}.{TableName}";

    /// <summary>A connection to the analytics database.</summary>
    public ClickHouseConnection Create() => new(_connectionString, _httpClient);

    /// <summary>A connection to the server's <c>default</c> database, for creating the analytics database.</summary>
    public ClickHouseConnection CreateForServer() => new(_serverConnectionString, _httpClient);

    public void Dispose() => _httpClient.Dispose();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex IdentifierPattern();
}
