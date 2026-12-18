using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Partners.Infrastructure.Persistence;

namespace Partners.Worker.Tests;

/// <summary>
/// Hosts Partners.Worker in-process in the <c>Testing</c> environment: telemetry off, no outbox relay, no Kafka consumer, no migrations
/// (appsettings.Testing.json), and the PostgreSQL write store swapped for SQLite in memory (see KYC's
/// <c>KycApiFactory</c>).
/// </summary>
public sealed class PartnersWorkerFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.UseEnvironment("Testing");
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<PartnersDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<PartnersDbContext>>();
            services.AddDbContext<PartnersDbContext>(options => options.UseSqlite(_connection));
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        _connection.Open();
        var host = base.CreateHost(builder);
        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<PartnersDbContext>().Database.EnsureCreated();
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
