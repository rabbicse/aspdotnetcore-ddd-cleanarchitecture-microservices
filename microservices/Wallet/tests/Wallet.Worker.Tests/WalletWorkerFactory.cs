using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Wallet.Infrastructure.Persistence;

namespace Wallet.Worker.Tests;

/// <summary>
/// Hosts Wallet.Worker in-process in the <c>Testing</c> environment: telemetry off, no outbox relay, no Kafka consumer
/// (appsettings.Testing.json), and the PostgreSQL write store swapped for SQLite in memory (see KYC's
/// <c>KycApiFactory</c>).
/// </summary>
public class WalletWorkerFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    /// <summary>Settles every cleared transfer in two legs (<c>Wallet:Sharding:ForceTwoLegTransfers</c>).</summary>
    protected virtual bool ForceTwoLegTransfers => false;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.UseEnvironment("Testing");
        builder.UseSetting("Wallet:Sharding:ForceTwoLegTransfers", ForceTwoLegTransfers ? "true" : "false");
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<WalletDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<WalletDbContext>>();
            services.AddDbContext<WalletDbContext>(options => options.UseSqlite(_connection));
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        _connection.Open();
        var host = base.CreateHost(builder);
        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<WalletDbContext>().Database.EnsureCreated();
        return host;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _connection.Dispose();
        }
    }
}

/// <summary>Wallet.Worker with every cleared transfer settled in two legs through the clearing account (one shard).</summary>
public sealed class TwoLegWalletWorkerFactory : WalletWorkerFactory
{
    protected override bool ForceTwoLegTransfers => true;
}
