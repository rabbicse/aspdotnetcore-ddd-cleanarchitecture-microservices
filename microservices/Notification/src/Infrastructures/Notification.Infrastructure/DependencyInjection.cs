using Mehedi.EventBus;
using Mehedi.EventBus.Kafka;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Notification.Application.Abstractions.Email;
using Notification.Application.IntegrationEvents;
using Notification.Application.UseCases.Notifications.Repositories;
using Notification.Infrastructure.Email;
using Notification.Infrastructure.Messaging;
using Notification.Infrastructure.Persistence;
using Notification.Infrastructure.Persistence.Repositories;

namespace Notification.Infrastructure;

public static class DependencyInjection
{
    /// <summary>The database connection string's name (<c>ConnectionStrings:NotificationConnection</c>).</summary>
    public const string ConnectionStringName = "NotificationConnection";

    /// <summary>The Kafka bootstrap servers' connection string name (<c>ConnectionStrings:Kafka</c>), as in KYC.</summary>
    public const string KafkaConnectionStringName = "Kafka";

    /// <summary>Settings of the Kafka connection (<see cref="KafkaOptions"/>).</summary>
    public const string KafkaSectionName = "Messaging:Kafka";

    /// <summary>
    /// Registers Notification's infrastructure: its database on PostgreSQL (<see cref="NotificationDbContext"/>, holding
    /// the notifications log and the inbox, and the "db" readiness check), the SMTP sender (<see cref="SmtpOptions"/>)
    /// and the event bus with Kafka as the transport (the consumer uses the producer only to dead-letter).
    /// Notification publishes nothing, so there is no outbox.
    /// </summary>
    /// <exception cref="InvalidOperationException"><c>ConnectionStrings:NotificationConnection</c> is missing.</exception>
    public static IServiceCollection AddNotificationInfrastructureServices(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = configuration.GetConnectionString(ConnectionStringName)
            ?? throw new InvalidOperationException(
                $"Connection string 'ConnectionStrings:{ConnectionStringName}' is not configured.");

        // PostgreSQL through PgBouncer in transaction mode: no session state, and never EnableRetryOnFailure.
        // Put "No Reset On Close=true;Max Auto Prepare=0" in the connection string.
        services.AddDbContext<NotificationDbContext>(options => options.UseNpgsql(connectionString));
        services.AddHealthChecks().AddDbContextCheck<NotificationDbContext>("db", tags: ["ready"]);

        services.AddEventBus(bus => bus
            .AddEventsFromAssembly(typeof(NotificationTopics).Assembly)
            .AddKafka(options =>
            {
                configuration.GetSection(KafkaSectionName).Bind(options);
                if (string.IsNullOrWhiteSpace(options.BootstrapServers))
                {
                    options.BootstrapServers = configuration.GetConnectionString(KafkaConnectionStringName) ?? string.Empty;
                }
            }));

        // The notifications log (its own context per scope, see NotificationRepository) and the SMTP sender.
        services.AddScoped<INotificationRepository, NotificationRepository>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<SmtpOptions>()
            .Bind(configuration.GetSection(SmtpOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<IEmailSender, SmtpEmailSender>();

        return services;
    }

    /// <summary>
    /// Registers Notification.Worker's consumer: the handlers in Notification.Application behind the idempotent inbox
    /// (outermost filter, same database), and the Kafka consumer group on the topics of <see cref="ConsumerSettings"/>.
    /// Failures are retried with backoff, then dead-lettered to <c>notification.dlq</c>.
    /// <c>Messaging:Consumer:Enabled=false</c> registers the handlers but runs no consumer (Testing).
    /// </summary>
    public static IServiceCollection AddNotificationConsumers(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var bus = services.AddEventBus(bus => bus
            .AddInbox<NotificationDbContext>()
            .AddHandlersFromAssembly(typeof(NotificationTopics).Assembly));

        if (configuration.GetValue(ConsumerSettings.EnabledKey, defaultValue: true))
        {
            bus.AddKafkaConsumer(consumer => ConsumerSettings.Apply(configuration, consumer));
        }

        return services;
    }
}
