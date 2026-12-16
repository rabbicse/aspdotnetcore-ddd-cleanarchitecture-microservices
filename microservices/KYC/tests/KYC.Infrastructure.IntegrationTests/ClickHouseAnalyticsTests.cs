using ClickHouse.Client.Utility;
using KYC.Analytics.ClickHouse.Infrastructure;
using KYC.Analytics.ClickHouse.Infrastructure.Feed;
using KYC.Analytics.ClickHouse.Infrastructure.Storage;
using KYC.Application.UseCases.Customers.IntegrationEvents;
using KYC.Application.UseCases.Customers.Projections;
using KYC.Application.UseCases.Analytics.DTOs;
using KYC.Application.UseCases.Analytics.Repositories;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.ValueObjects;
using KYC.Infrastructure.IntegrationTests.Fixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace KYC.Infrastructure.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class ClickHouseAnalyticsTests(ClickHouseFixture clickHouse) : IClassFixture<ClickHouseFixture>
{
    private static readonly AnalyticsPeriod January = new(Utc(2026, 1, 1), Utc(2026, 2, 1));

    private static DateTime Utc(int year, int month, int day, int hour = 0) => new(year, month, day, hour, 0, 0, DateTimeKind.Utc);

    private ServiceProvider BuildProvider(string database)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Analytics:Enabled"] = "true",
                ["Analytics:BatchSize"] = "100",
                ["Analytics:FlushInterval"] = "00:00:00.200",
                ["ConnectionStrings:ClickHouse"] = clickHouse.ConnectionStringFor(database),
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddAnalyticsInfrastructureServices(configuration);
        services.AddAnalyticsFeedServices(configuration); // what KYC.Worker adds
        return services.BuildServiceProvider();
    }

    private static KycEventRow Row(Guid customer, string type, DateTime at, string country = "", string ageBand = "") =>
        new(Guid.NewGuid(), customer, type, type switch { "Verified" => "Verified", "Rejected" => "Rejected", _ => "Pending" },
            country, ageBand, at);

    /// <summary>
    /// The January cohort: four registrations (c1 verified after 1h, c2 rejected after 2h then verified, c3 pending,
    /// c4 verified after 4h then deleted), plus c5 registered in December and verified in January (not in the cohort).
    /// </summary>
    private static List<KycEventRow> SeedRows()
    {
        Guid c1 = Guid.NewGuid(), c2 = Guid.NewGuid(), c3 = Guid.NewGuid(), c4 = Guid.NewGuid(), c5 = Guid.NewGuid();
        return
        [
            Row(c1, "Created", Utc(2026, 1, 5, 10), "United Kingdom", "25-34"),
            Row(c1, "Verified", Utc(2026, 1, 5, 11)),
            Row(c2, "Created", Utc(2026, 1, 6, 10), "United Kingdom", "35-44"),
            Row(c2, "Rejected", Utc(2026, 1, 6, 12)),
            Row(c2, "Updated", Utc(2026, 1, 7, 9), "United Kingdom", "35-44"),
            Row(c2, "Verified", Utc(2026, 1, 7, 10)),
            Row(c3, "Created", Utc(2026, 1, 7, 10), "France", "25-34"),
            Row(c4, "Created", Utc(2026, 1, 8, 10), "", "18-24"),
            Row(c4, "Verified", Utc(2026, 1, 8, 14)),
            Row(c4, "Deleted", Utc(2026, 1, 9, 10), "", "18-24"),
            Row(c5, "Created", Utc(2025, 12, 20, 10), "Germany", "45-54"),
            Row(c5, "Verified", Utc(2026, 1, 2, 10)),
        ];
    }

    private static async Task<IKycAnalytics> SeededAsync(ServiceProvider provider)
    {
        await provider.GetRequiredService<IAnalyticsEventSink>().InsertAsync(SeedRows(), CancellationToken.None);
        return provider.GetRequiredService<IKycAnalytics>();
    }

    [Fact]
    public async Task The_schema_is_created_idempotently_as_a_replacing_merge_tree()
    {
        await using var provider = BuildProvider(ClickHouseFixture.NewDatabaseName());
        var schema = provider.GetRequiredService<ClickHouseSchema>();
        var connections = provider.GetRequiredService<ClickHouseConnectionFactory>();

        await schema.EnsureCreatedAsync(CancellationToken.None);
        // A second process (a fresh schema object) runs the same DDL against the existing table.
        using (var again = new ClickHouseSchema(connections))
        {
            await again.EnsureCreatedAsync(CancellationToken.None);
        }

        using var connection = connections.Create();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT engine, sorting_key, partition_key FROM system.tables WHERE database = {db:String} AND name = 'kyc_customer_events'";
        command.AddParameter("db", connections.Database);
        using var reader = await command.ExecuteReaderAsync();

        Assert.True(await reader.ReadAsync());
        Assert.Equal("ReplacingMergeTree", reader.GetString(0));
        Assert.Equal("customer_id, occurred_on, event_id", reader.GetString(1));
        Assert.Equal("toYYYYMM(occurred_on)", reader.GetString(2));

        command.CommandText =
            "SELECT groupArray(name) FROM (SELECT name FROM system.columns WHERE database = {db:String} AND table = 'kyc_customer_events' ORDER BY position)";
        var columns = (string[])(await command.ExecuteScalarAsync())!;
        Assert.Equal(["event_id", "customer_id", "event_type", "status", "country", "age_band", "occurred_on"], columns);
    }

    [Fact]
    public async Task A_redelivered_event_is_counted_once()
    {
        await using var provider = BuildProvider(ClickHouseFixture.NewDatabaseName());
        var sink = provider.GetRequiredService<IAnalyticsEventSink>();
        var connections = provider.GetRequiredService<ClickHouseConnectionFactory>();
        var rows = SeedRows();

        await sink.InsertAsync(rows, CancellationToken.None);
        await sink.InsertAsync(rows, CancellationToken.None); // redelivery of the same events

        using var connection = connections.Create();
        var raw = Convert.ToInt64(await connection.ExecuteScalarAsync($"SELECT count() FROM {connections.QualifiedTableName}"));
        var final = Convert.ToInt64(await connection.ExecuteScalarAsync($"SELECT count() FROM {connections.QualifiedTableName} FINAL"));
        Assert.InRange(raw, rows.Count, rows.Count * 2); // both copies stored until a merge (which may already have run)
        Assert.Equal(rows.Count, final);                // FINAL always sees one copy

        // The queries read with FINAL, so the duplicates do not inflate them.
        var funnel = await provider.GetRequiredService<IKycAnalytics>().GetFunnelAsync(January, CancellationToken.None);
        Assert.Equal(4, funnel.Registrations);

        await connection.ExecuteStatementAsync($"OPTIMIZE TABLE {connections.QualifiedTableName} FINAL");
        var merged = Convert.ToInt64(await connection.ExecuteScalarAsync($"SELECT count() FROM {connections.QualifiedTableName}"));
        Assert.Equal(rows.Count, merged);
    }

    [Fact]
    public async Task The_funnel_counts_each_registration_by_its_first_decision()
    {
        await using var provider = BuildProvider(ClickHouseFixture.NewDatabaseName());
        var analytics = await SeededAsync(provider);

        var funnel = await analytics.GetFunnelAsync(January, CancellationToken.None);

        Assert.Equal(
            new FunnelReport(January.From, January.To, Registrations: 4, Verified: 2, Rejected: 1, Pending: 1, VerificationRate: 0.5),
            funnel);
    }

    [Fact]
    public async Task Verification_time_covers_the_first_decision_of_each_decided_registration()
    {
        await using var provider = BuildProvider(ClickHouseFixture.NewDatabaseName());
        var analytics = await SeededAsync(provider);

        var report = await analytics.GetVerificationTimeAsync(January, CancellationToken.None);

        // 1h, 2h and 4h.
        Assert.Equal(3, report.Decided);
        Assert.Equal(8400, report.AverageSeconds);
        Assert.Equal(7200, report.MedianSeconds);
        Assert.Equal(14400, report.P95Seconds);
    }

    [Fact]
    public async Task An_empty_period_has_no_durations()
    {
        await using var provider = BuildProvider(ClickHouseFixture.NewDatabaseName());
        var analytics = await SeededAsync(provider);
        var march = new AnalyticsPeriod(Utc(2026, 3, 1), Utc(2026, 4, 1));

        var report = await analytics.GetVerificationTimeAsync(march, CancellationToken.None);
        var funnel = await analytics.GetFunnelAsync(march, CancellationToken.None);

        Assert.Equal(new VerificationTimeReport(march.From, march.To, 0, null, null, null), report);
        Assert.Equal(0, funnel.Registrations);
        Assert.Empty(await analytics.GetDailyCountsAsync(march, CancellationToken.None));
    }

    [Fact]
    public async Task Daily_counts_every_event_in_the_period_by_day_and_type()
    {
        await using var provider = BuildProvider(ClickHouseFixture.NewDatabaseName());
        var analytics = await SeededAsync(provider);

        var days = await analytics.GetDailyCountsAsync(new AnalyticsPeriod(Utc(2026, 1, 5), Utc(2026, 1, 8)), CancellationToken.None);

        Assert.Equal(
        [
            new DailyEventCount(new DateOnly(2026, 1, 5), "Created", 1),
            new DailyEventCount(new DateOnly(2026, 1, 5), "Verified", 1),
            new DailyEventCount(new DateOnly(2026, 1, 6), "Created", 1),
            new DailyEventCount(new DateOnly(2026, 1, 6), "Rejected", 1),
            new DailyEventCount(new DateOnly(2026, 1, 7), "Created", 1),
            new DailyEventCount(new DateOnly(2026, 1, 7), "Updated", 1),
            new DailyEventCount(new DateOnly(2026, 1, 7), "Verified", 1),
        ], days);
    }

    [Fact]
    public async Task Registrations_break_down_by_country_and_age_band_at_registration()
    {
        await using var provider = BuildProvider(ClickHouseFixture.NewDatabaseName());
        var analytics = await SeededAsync(provider);

        var countries = await analytics.GetBreakdownAsync(AnalyticsDimension.Country, January, CancellationToken.None);
        var bands = await analytics.GetBreakdownAsync(AnalyticsDimension.AgeBand, January, CancellationToken.None);

        Assert.Equal(
        [
            BreakdownRow.Create("United Kingdom", 2, 1, 1),
            BreakdownRow.Create("", 1, 1, 0),
            BreakdownRow.Create("France", 1, 0, 0),
        ], countries);
        Assert.Equal(
        [
            BreakdownRow.Create("25-34", 2, 1, 0),
            BreakdownRow.Create("18-24", 1, 1, 0),
            BreakdownRow.Create("35-44", 1, 0, 1),
        ], bands);
    }

    [Fact]
    public async Task Customer_events_flow_through_the_projection_and_writer_into_clickhouse()
    {
        await using var provider = BuildProvider(ClickHouseFixture.NewDatabaseName());
        var writer = provider.GetServices<IHostedService>().OfType<AnalyticsEventWriter>().Single();
        await using var scope = provider.CreateAsyncScope();
        var projection = scope.ServiceProvider.GetServices<ICustomerProjection>().OfType<AnalyticsCustomerProjection>().Single();
        var clock = new FixedClock(new DateTimeOffset(2026, 1, 15, 8, 0, 0, TimeSpan.Zero));
        var customer = Customer.Register(
            PersonName.Create("Ada", "Lovelace"), DateOfBirth.Create(new DateOnly(1990, 5, 17), clock),
            new Address(null, null, null, "Norway", null), clock);
        customer.Verify(clock);

        await writer.StartAsync(CancellationToken.None);
        var mapper = new CustomerIntegrationEventMapper();
        foreach (var domainEvent in customer.DomainEvents)
        {
            var @event = (CustomerIntegrationEvent)mapper.Map(domainEvent)!.Event;
            await projection.ProjectAsync(new CustomerProjectionContext(@event, CustomerSnapshot.From(customer)), CancellationToken.None);
        }

        var analytics = provider.GetRequiredService<IKycAnalytics>();
        IReadOnlyList<BreakdownRow> countries = [];
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (countries.Count == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(200);
            countries = await analytics.GetBreakdownAsync(AnalyticsDimension.Country, January, CancellationToken.None);
        }

        await writer.StopAsync(CancellationToken.None);

        Assert.Equal([BreakdownRow.Create("Norway", 1, 1, 0)], countries);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
