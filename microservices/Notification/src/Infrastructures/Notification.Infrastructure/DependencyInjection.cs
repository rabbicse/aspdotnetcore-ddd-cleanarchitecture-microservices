using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Notification.Infrastructure;

public static class DependencyInjection
{
    /// <summary>The database connection string's name (<c>ConnectionStrings:NotificationConnection</c>).</summary>
    public const string ConnectionStringName = "NotificationConnection";

    /// <summary>The Kafka bootstrap servers' connection string name (<c>ConnectionStrings:Kafka</c>), as in KYC.</summary>
    public const string KafkaConnectionStringName = "Kafka";

    /// <summary>Registers Notification's infrastructure. A skeleton: nothing is wired yet.</summary>
    public static IServiceCollection AddNotificationInfrastructureServices(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        // TODO(persistence): EF Core DbContext on PostgreSQL (database "notification", reached through PgBouncer in transaction
        //   mode: no session state, never EnableRetryOnFailure), its migrations, the repository and the unit of work.
        //   Add a "db" readiness health check (AddDbContextCheck, tag "ready").
        // TODO(messaging): Mehedi.EventBus 3.x once it is on nuget.org: the transactional outbox (domain events mapped to
        //   versioned integration events, published by the relay) and the idempotent inbox for consumed events.
        //   Headers as in KYC: event-name, event-id, occurred-on and the W3C trace context.
        // TODO(notification): SMTP sender (Mailpit in compose), templates per event, retry with backoff and the
        //   notification.dlq dead-letter topic after the last attempt.
        return services;
    }
}
