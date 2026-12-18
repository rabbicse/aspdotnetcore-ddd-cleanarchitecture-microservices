using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Monitoring;
using KYC.Infrastructure.IntegrationTests.Fixtures;
using KYC.Read.Mongo.Infrastructure;
using KYC.Read.Mongo.Infrastructure.Monitoring;
using Mehedi.Application.SharedKernel.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;

namespace KYC.Infrastructure.IntegrationTests;

/// <summary>The stuck-onboarding count over the MongoDB read model (its own container: the counts span the collection).</summary>
[Trait("Category", "Integration")]
public sealed class MongoPendingCustomerStatisticsTests(MongoFixture mongo) : IClassFixture<MongoFixture>
{
    private static readonly DateTime Now = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Dob = new(1990, 5, 17, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Pending_customers_are_counted_and_the_ones_waiting_since_the_cutoff_are_stuck()
    {
        using var provider = BuildProvider();
        var readDb = provider.GetRequiredService<IReadDbContext>();
        var reader = provider.GetRequiredService<IPendingCustomerStatisticsReader>();

        Assert.Equal(PendingCustomerStatistics.None, await reader.ReadAsync(Now.AddMinutes(-15), CancellationToken.None));

        await UpsertAsync(readDb, Pending(Now.AddMinutes(-40)));  // stuck
        await UpsertAsync(readDb, Pending(Now.AddMinutes(-15)));  // stuck: exactly at the cutoff
        await UpsertAsync(readDb, Pending(Now.AddMinutes(-2)));   // waiting, not stuck
        await UpsertAsync(readDb, Pending(null));                 // projected before pendingSince existed: unknown age
        await UpsertAsync(readDb, new CustomerQueryModel(Guid.NewGuid(), "Ada", "Lovelace", Dob, "Verified"));
        await UpsertAsync(readDb, Pending(Now.AddHours(-1)).WithStatus("Rejected", "x"));

        var statistics = await reader.ReadAsync(Now.AddMinutes(-15), CancellationToken.None);

        Assert.Equal(new PendingCustomerStatistics(4, 2, Now.AddMinutes(-40)), statistics);
        Assert.Equal(DateTimeKind.Utc, statistics.OldestPendingSince!.Value.Kind);

        // The first read created the index the aggregation uses.
        var indexes = await (await ((IMongoDatabase)readDb.GetDatabaseContext())
            .GetCollection<BsonDocument>(nameof(CustomerQueryModel)).Indexes.ListAsync()).ToListAsync();
        Assert.Contains(indexes, index => index["name"] == PendingCustomerStatisticsReader.IndexName);
    }

    [Fact]
    public async Task Pending_since_round_trips_through_the_read_model()
    {
        using var provider = BuildProvider();
        var readDb = provider.GetRequiredService<IReadDbContext>();
        var model = Pending(Now.AddMinutes(-3));
        await UpsertAsync(readDb, model);

        var found = await readDb.GetByIdAsync<CustomerQueryModel, Guid>(model.Id);

        Assert.Equal(Now.AddMinutes(-3), found!.PendingSince);
    }

    private static CustomerQueryModel Pending(DateTime? since) =>
        new(Guid.NewGuid(), "Ada", "Lovelace", Dob) { PendingSince = since };

    private static Task UpsertAsync(IReadDbContext readDb, CustomerQueryModel model) =>
        readDb.UpsertAsync(model, filter => filter.Id == model.Id);

    private ServiceProvider BuildProvider()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:NoSqlConnection"] = mongo.ConnectionString })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddReadInfrastructureServices(configuration);
        return services.BuildServiceProvider();
    }
}
