using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Notification.Application.Abstractions.Email;
using Notification.Application.UseCases.Notifications.Repositories;
using Notification.Infrastructure.Persistence;
using Notification.Worker.Tests.Fakes;

namespace Notification.Worker.Tests;

/// <summary>
/// Hosts Notification.Worker in-process in the <c>Testing</c> environment: telemetry off, no Kafka consumer
/// (appsettings.Testing.json), the PostgreSQL database swapped for SQLite in memory (the inbox), and the notifications
/// log and the SMTP sender swapped for fakes (see KYC's <c>KycApiFactory</c>).
/// </summary>
public sealed class NotificationWorkerFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    /// <summary>What the worker sent, instead of SMTP.</summary>
    public RecordingEmailSender Email { get; } = new();

    /// <summary>The notifications log, instead of the EF one.</summary>
    public InMemoryNotificationRepository Notifications { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.UseEnvironment("Testing");
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<NotificationDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<NotificationDbContext>>();
            services.AddDbContext<NotificationDbContext>(options => options.UseSqlite(_connection));

            services.RemoveAll<IEmailSender>();
            services.AddSingleton<IEmailSender>(Email);
            services.RemoveAll<INotificationRepository>();
            services.AddSingleton<INotificationRepository>(Notifications);
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        _connection.Open();
        var host = base.CreateHost(builder);
        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<NotificationDbContext>().Database.EnsureCreated();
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
