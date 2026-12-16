using KYC.Analytics.ClickHouse.Infrastructure;
using KYC.Analytics.ClickHouse.Infrastructure.Feed;
using KYC.Analytics.ClickHouse.Infrastructure.Storage;
using KYC.Application.UseCases.Analytics.Repositories;
using KYC.Application.UseCases.Customers.Projections;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace KYC.Infrastructure.UnitTests.Analytics;

public class AnalyticsDependencyInjectionTests
{
    private static IConfiguration Config(params (string Key, string Value)[] settings) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(setting => setting.Key, setting => (string?)setting.Value))
            .Build();

    [Fact]
    public void Analytics_is_off_unless_enabled()
    {
        var configuration = Config();
        var services = new ServiceCollection().AddSingleton(configuration).AddAnalyticsInfrastructureServices(configuration);

        using var provider = services.BuildServiceProvider();
        Assert.IsType<DisabledKycAnalytics>(provider.GetRequiredService<IKycAnalytics>());
        Assert.DoesNotContain(services, descriptor => descriptor.ImplementationType == typeof(AnalyticsEventWriter));
    }

    [Fact]
    public void Enabled_analytics_requires_a_clickhouse_connection_string()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddAnalyticsInfrastructureServices(Config(("Analytics:Enabled", "true"))));

        Assert.Contains("ConnectionStrings:ClickHouse", error.Message);
    }

    [Fact]
    public void Enabled_analytics_queries_clickhouse_but_the_api_runs_no_feed()
    {
        var configuration = Config(
            ("Analytics:Enabled", "true"),
            ("ConnectionStrings:ClickHouse", "Host=localhost;Port=8123;Username=kyc;Password=x;Database=kyc_analytics"));
        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(configuration)
            .AddAnalyticsInfrastructureServices(configuration);

        using var provider = services.BuildServiceProvider();

        Assert.IsType<ClickHouseKycAnalytics>(provider.GetRequiredService<IKycAnalytics>());
        Assert.DoesNotContain(provider.GetServices<IHostedService>(), service => service is AnalyticsEventWriter);
        Assert.Equal("kyc_analytics.kyc_customer_events", provider.GetRequiredService<ClickHouseConnectionFactory>().QualifiedTableName);
    }

    [Fact]
    public void The_feed_registers_the_projection_and_the_writer_when_enabled()
    {
        var configuration = Config(
            ("Analytics:Enabled", "true"),
            ("ConnectionStrings:ClickHouse", "Host=localhost;Port=8123;Username=kyc;Password=x;Database=kyc_analytics"));
        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(configuration)
            .AddAnalyticsFeedServices(configuration);

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.Contains(provider.GetServices<IHostedService>(), service => service is AnalyticsEventWriter);
        Assert.Contains(scope.ServiceProvider.GetServices<ICustomerProjection>(), projection => projection is AnalyticsCustomerProjection);
    }

    [Fact]
    public void The_feed_is_off_unless_enabled()
    {
        var configuration = Config();
        var services = new ServiceCollection().AddAnalyticsFeedServices(configuration);

        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(ICustomerProjection));
        Assert.DoesNotContain(services, descriptor => descriptor.ImplementationType == typeof(AnalyticsEventWriter));
    }

    [Theory]
    [InlineData("kyc-analytics")]
    [InlineData("1kyc")]
    public void The_database_name_must_be_a_plain_identifier(string database)
    {
        Assert.Throws<ArgumentException>(() =>
            new ClickHouseConnectionFactory($"Host=localhost;Port=8123;Database={database}"));
    }
}
