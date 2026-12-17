using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Screening.Application.UseCases.Sanctions.Repositories;
using Screening.Application.UseCases.Screenings.Repositories;
using Screening.Infrastructure.Persistence;

namespace Screening.Worker.Tests;

/// <summary>
/// Hosts Screening.Worker in-process in the <c>Testing</c> environment: telemetry off, no outbox relay, no Kafka consumer
/// (appsettings.Testing.json), no key cleanup, Elasticsearch replaced by
/// tests/Shared/DatabaseBackedSearch.cs, and the PostgreSQL write store swapped for SQLite in memory (see KYC's
/// <c>KycApiFactory</c>).
/// </summary>
public sealed class ScreeningWorkerFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.UseEnvironment("Testing");
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<ScreeningDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<ScreeningDbContext>>();
            services.AddDbContext<ScreeningDbContext>(options => options.UseSqlite(_connection));

            // No Elasticsearch in-process: an always-in-sync "index" over the test database (tests/Shared).
            services.RemoveAll<ISanctionsMatcher>();
            services.AddSingleton<DatabaseSanctionsMatcher>();
            services.AddSingleton<ISanctionsMatcher>(provider => provider.GetRequiredService<DatabaseSanctionsMatcher>());
            services.RemoveAll<IScreeningCheckSearch>();
            services.AddSingleton<IScreeningCheckSearch, DatabaseScreeningCheckSearch>();
        });
    }

    /// <summary>The stand-in sanctions index (switch it off, or make it lag, to test the waiting).</summary>
    public DatabaseSanctionsMatcher Sanctions => Services.GetRequiredService<DatabaseSanctionsMatcher>();

    protected override IHost CreateHost(IHostBuilder builder)
    {
        _connection.Open();
        var host = base.CreateHost(builder);
        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ScreeningDbContext>().Database.EnsureCreated();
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
