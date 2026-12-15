using ClickHouse.Client.ADO;
using Testcontainers.ClickHouse;

namespace KYC.Infrastructure.IntegrationTests.Fixtures;

/// <summary>One ClickHouse container per test class. Each test gets its own database through <see cref="ConnectionStringFor"/>.</summary>
public sealed class ClickHouseFixture : IAsyncLifetime
{
    private readonly ClickHouseContainer _container = new ClickHouseBuilder()
        .WithImage("clickhouse/clickhouse-server:25.8")
        .Build();

    /// <summary>A connection string for <paramref name="database"/> (created by the code under test, not here).</summary>
    public string ConnectionStringFor(string database) =>
        new ClickHouseConnectionStringBuilder(_container.GetConnectionString()) { Database = database }.ConnectionString;

    /// <summary>A fresh, unique database name.</summary>
    public static string NewDatabaseName() => $"kyc_it_{Guid.NewGuid():N}";

    public Task InitializeAsync() => _container.StartAsync();

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();
}
