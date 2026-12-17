using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Repositories;
using KYC.Infrastructure.IntegrationTests.Fixtures;
using KYC.Read.Mongo.Infrastructure;
using Mehedi.Application.SharedKernel.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace KYC.Infrastructure.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class MongoReadSideTests(MongoFixture mongo) : IClassFixture<MongoFixture>
{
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

    // A date of birth is stored as midnight UTC (see CustomerEventHandler.ToQueryModel); an unspecified kind would be
    // read back shifted by the machine's UTC offset.
    private static CustomerQueryModel NewModel(Guid id, string firstName = "Ada") =>
        new(id, firstName, "Lovelace", new DateTime(1990, 5, 17, 0, 0, 0, DateTimeKind.Utc));

    [Fact]
    public async Task An_upserted_customer_can_be_found_by_id()
    {
        using var provider = BuildProvider();
        var synchronizeDb = provider.GetRequiredService<IReadDbContext>();
        var id = Guid.NewGuid();
        var model = NewModel(id);

        await synchronizeDb.UpsertAsync(model, filter => filter.Id == model.Id);

        await using var scope = provider.CreateAsyncScope();
        var found = await scope.ServiceProvider.GetRequiredService<ICustomerQueryRepository>().GetByIdAsync(id);

        Assert.NotNull(found);
        Assert.Equal(id, found.Id);
        Assert.Equal("Ada", found.FirstName);
        Assert.Equal("Lovelace", found.LastName);
        Assert.Equal(new DateTime(1990, 5, 17, 0, 0, 0, DateTimeKind.Utc), found.Dob);
    }

    [Fact]
    public async Task Uploaded_documents_round_trip_through_the_read_model()
    {
        using var provider = BuildProvider();
        var id = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        var uploadedAt = new DateTime(2026, 12, 16, 9, 30, 0, DateTimeKind.Utc);
        var model = new CustomerQueryModel(id, "Ada", "Lovelace", new DateTime(1990, 5, 17, 0, 0, 0, DateTimeKind.Utc))
        {
            Documents = [new CustomerDocumentQueryModel(documentId, "Selfie", "image/png", 1234, uploadedAt)],
        };

        await provider.GetRequiredService<IReadDbContext>().UpsertAsync(model, filter => filter.Id == id);

        await using var scope = provider.CreateAsyncScope();
        var found = await scope.ServiceProvider.GetRequiredService<ICustomerQueryRepository>().GetByIdAsync(id);

        var document = Assert.Single(found!.Documents);
        Assert.Equal(new CustomerDocumentQueryModel(documentId, "Selfie", "image/png", 1234, uploadedAt), document);
    }

    [Fact]
    public async Task A_customer_is_found_by_its_owner_and_only_by_its_exact_owner()
    {
        using var provider = BuildProvider();
        var owner = $"user-{Guid.NewGuid():N}";
        var id = Guid.NewGuid();
        var readDb = provider.GetRequiredService<IReadDbContext>();
        await readDb.UpsertAsync(new CustomerQueryModel(id, "Ada", "Lovelace", new DateTime(1990, 5, 17, 0, 0, 0, DateTimeKind.Utc)) { OwnerId = owner }, f => f.Id == id);
        var unowned = Guid.NewGuid();
        await readDb.UpsertAsync(NewModel(unowned), f => f.Id == unowned);

        await using var scope = provider.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ICustomerQueryRepository>();
        var mine = await repository.GetByOwnerAsync(owner);
        var prefix = await repository.GetByOwnerAsync(owner[..^1]);
        var byId = await repository.GetByIdAsync(id);

        Assert.Equal(id, mine?.Id);
        Assert.Equal(owner, mine?.OwnerId);
        Assert.Null(prefix);
        Assert.Equal(owner, byId?.OwnerId);
        Assert.Null((await repository.GetByIdAsync(unowned))?.OwnerId);
    }

    [Fact]
    public async Task A_customer_stored_before_documents_existed_reads_back_with_none()
    {
        using var provider = BuildProvider();
        var id = Guid.NewGuid();
        var collection = ((MongoDB.Driver.IMongoDatabase)provider.GetRequiredService<IReadDbContext>().GetDatabaseContext())
            .GetCollection<MongoDB.Bson.BsonDocument>(nameof(CustomerQueryModel));
        await collection.InsertOneAsync(new MongoDB.Bson.BsonDocument
        {
            // As the read side stores it: legacy C# Guid bytes, camelCase element names.
            ["_id"] = new MongoDB.Bson.BsonBinaryData(id, MongoDB.Bson.GuidRepresentation.CSharpLegacy),
            ["firstName"] = "Old", ["lastName"] = "Record", ["dob"] = new DateTime(1990, 5, 17, 0, 0, 0, DateTimeKind.Utc),
            ["status"] = "Pending",
        });

        await using var scope = provider.CreateAsyncScope();
        var found = await scope.ServiceProvider.GetRequiredService<ICustomerQueryRepository>().GetByIdAsync(id);

        Assert.NotNull(found);
        Assert.Empty(found.Documents);
    }

    [Fact]
    public async Task Upserting_the_same_customer_twice_keeps_a_single_document()
    {
        using var provider = BuildProvider();
        var synchronizeDb = provider.GetRequiredService<IReadDbContext>();
        var id = Guid.NewGuid();

        await synchronizeDb.UpsertAsync(NewModel(id, "Ada"), filter => filter.Id == id);
        await synchronizeDb.UpsertAsync(NewModel(id, "Augusta"), filter => filter.Id == id);

        await using var scope = provider.CreateAsyncScope();
        var all = await scope.ServiceProvider.GetRequiredService<ICustomerQueryRepository>().GetAllCollectionAsync();

        var matching = Assert.Single(all.Items.Where(customer => customer?.Id == id));
        Assert.Equal("Augusta", matching!.FirstName);
    }

    [Fact]
    public async Task Customers_that_share_a_first_name_can_coexist()
    {
        using var provider = BuildProvider();
        var synchronizeDb = provider.GetRequiredService<IReadDbContext>();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        await synchronizeDb.UpsertAsync(NewModel(first, "Sam"), filter => filter.Id == first);
        await synchronizeDb.UpsertAsync(NewModel(second, "Sam"), filter => filter.Id == second);

        await using var scope = provider.CreateAsyncScope();
        var all = (await scope.ServiceProvider.GetRequiredService<ICustomerQueryRepository>().GetAllCollectionAsync()).Items;

        Assert.Contains(all, customer => customer?.Id == first);
        Assert.Contains(all, customer => customer?.Id == second);
    }

    [Fact]
    public async Task Pages_are_stable_and_cover_every_customer_exactly_once()
    {
        using var provider = BuildProvider();
        var synchronizeDb = provider.GetRequiredService<IReadDbContext>();
        foreach (var id in Enumerable.Range(0, 7).Select(_ => Guid.NewGuid()))
        {
            await synchronizeDb.UpsertAsync(NewModel(id, "Paged"), filter => filter.Id == id);
        }

        await using var scope = provider.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ICustomerQueryRepository>();
        var expected = (await repository.GetAllCollectionAsync()).Items.Select(customer => customer.Id).ToList();

        // Other tests in this class share the collection, so compare against everything that is there.
        const int pageSize = 3;
        var seen = new List<Guid>();
        for (var page = 1; ; page++)
        {
            var result = await repository.GetCollectionAsync(page, pageSize);
            Assert.Equal(expected.Count, result.Total);
            Assert.True(result.Items.Count <= pageSize);
            if (result.Items.Count == 0)
            {
                break;
            }

            seen.AddRange(result.Items.Select(customer => customer.Id));
        }

        Assert.Equal(expected.Order(), seen.Order());
        Assert.Equal(seen.Count, seen.Distinct().Count());

        // Stable: the same page twice returns the same customers in the same order.
        var again = await repository.GetCollectionAsync(2, pageSize);
        Assert.Equal(seen.Skip(pageSize).Take(pageSize), again.Items.Select(customer => customer.Id));
    }

    [Fact]
    public async Task A_page_past_the_end_is_empty_but_still_counts_the_customers()
    {
        using var provider = BuildProvider();
        var synchronizeDb = provider.GetRequiredService<IReadDbContext>();
        var id = Guid.NewGuid();
        await synchronizeDb.UpsertAsync(NewModel(id), filter => filter.Id == id);

        await using var scope = provider.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<ICustomerQueryRepository>().GetCollectionAsync(100_000, 100);

        Assert.Empty(result.Items);
        Assert.True(result.Total >= 1);
    }

    [Fact]
    public async Task An_unknown_id_is_not_found()
    {
        using var provider = BuildProvider();

        await using var scope = provider.CreateAsyncScope();
        var found = await scope.ServiceProvider.GetRequiredService<ICustomerQueryRepository>().GetByIdAsync(Guid.NewGuid());

        Assert.Null(found);
    }
}
