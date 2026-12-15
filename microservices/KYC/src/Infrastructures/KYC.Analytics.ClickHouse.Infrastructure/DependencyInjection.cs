using KYC.Analytics.ClickHouse.Infrastructure.Feed;
using KYC.Analytics.ClickHouse.Infrastructure.Storage;
using KYC.Application.UseCases.Analytics.Repositories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace KYC.Analytics.ClickHouse.Infrastructure;

/// <summary>Dependency injection for KYC analytics on ClickHouse.</summary>
public static class DependencyInjection
{
    public const string ConnectionStringName = "ClickHouse";

    /// <summary>
    /// Registers analytics. When <c>Analytics:Enabled</c> is true: the projection that turns customer domain events into
    /// fact rows, the buffer and background writer that batch them into ClickHouse, and <see cref="IKycAnalytics"/>
    /// over ClickHouse. When it is false (the default): only a disabled <see cref="IKycAnalytics"/>, so the analytics
    /// endpoints answer 503 and nothing touches ClickHouse.
    /// </summary>
    /// <exception cref="InvalidOperationException">Analytics is enabled but <c>ConnectionStrings:ClickHouse</c> is missing.</exception>
    public static IServiceCollection AddAnalyticsInfrastructureServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<AnalyticsOptions>()
            .BindConfiguration(AnalyticsOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        if (!configuration.GetValue<bool>($"{AnalyticsOptions.SectionName}:{nameof(AnalyticsOptions.Enabled)}"))
        {
            services.TryAddSingleton<IKycAnalytics, DisabledKycAnalytics>();
            return services;
        }

        var connectionString = configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Analytics is enabled but connection string 'ConnectionStrings:{ConnectionStringName}' is not configured.");
        }

        services.AddSingleton(_ => new ClickHouseConnectionFactory(connectionString));
        services.AddSingleton<ClickHouseSchema>();
        services.AddSingleton<IAnalyticsEventSink, ClickHouseEventSink>();
        services.AddSingleton<AnalyticsEventBuffer>();
        services.AddHostedService<AnalyticsEventWriter>();
        services.TryAddSingleton<IKycAnalytics, ClickHouseKycAnalytics>();

        // Registers CustomerAnalyticsProjection (merged with the application layer's MediatR registration).
        services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(typeof(DependencyInjection).Assembly));

        return services;
    }
}
