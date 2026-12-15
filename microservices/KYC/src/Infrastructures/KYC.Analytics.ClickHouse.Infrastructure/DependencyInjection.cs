using KYC.Analytics.ClickHouse.Infrastructure.Feed;
using KYC.Analytics.ClickHouse.Infrastructure.Storage;
using KYC.Application.UseCases.Customers.Projections;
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
    /// Registers the analytics queries (used by the API). When <c>Analytics:Enabled</c> is true, <see cref="IKycAnalytics"/>
    /// runs over ClickHouse. When it is false (the default), a disabled <see cref="IKycAnalytics"/> makes the analytics
    /// endpoints answer 503, and nothing touches ClickHouse.
    /// </summary>
    /// <exception cref="InvalidOperationException">Analytics is enabled but <c>ConnectionStrings:ClickHouse</c> is missing.</exception>
    public static IServiceCollection AddAnalyticsInfrastructureServices(this IServiceCollection services, IConfiguration configuration)
    {
        if (!AddAnalyticsCore(services, configuration))
        {
            services.TryAddSingleton<IKycAnalytics, DisabledKycAnalytics>();
            return services;
        }

        services.TryAddSingleton<IKycAnalytics, ClickHouseKycAnalytics>();
        return services;
    }

    /// <summary>
    /// Registers the analytics feed (used by KYC.Worker) when <c>Analytics:Enabled</c> is true: the projection that turns
    /// customer events into fact rows, and the buffer and background writer that batch them into ClickHouse.
    /// </summary>
    /// <exception cref="InvalidOperationException">Analytics is enabled but <c>ConnectionStrings:ClickHouse</c> is missing.</exception>
    public static IServiceCollection AddAnalyticsFeedServices(this IServiceCollection services, IConfiguration configuration)
    {
        if (!AddAnalyticsCore(services, configuration))
        {
            return services;
        }

        services.TryAddSingleton<IAnalyticsEventSink, ClickHouseEventSink>();
        services.TryAddSingleton<AnalyticsEventBuffer>();
        services.AddHostedService<AnalyticsEventWriter>();
        services.AddScoped<ICustomerProjection, AnalyticsCustomerProjection>();
        return services;
    }

    /// <summary>Options, and the ClickHouse connection when analytics is enabled. Returns whether it is.</summary>
    private static bool AddAnalyticsCore(IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<AnalyticsOptions>()
            .BindConfiguration(AnalyticsOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        if (!configuration.GetValue<bool>($"{AnalyticsOptions.SectionName}:{nameof(AnalyticsOptions.Enabled)}"))
        {
            return false;
        }

        var connectionString = configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Analytics is enabled but connection string 'ConnectionStrings:{ConnectionStringName}' is not configured.");
        }

        services.TryAddSingleton(_ => new ClickHouseConnectionFactory(connectionString));
        services.TryAddSingleton<ClickHouseSchema>();
        return true;
    }
}
