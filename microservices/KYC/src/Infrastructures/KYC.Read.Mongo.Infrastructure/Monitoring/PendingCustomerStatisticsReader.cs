using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Monitoring;
using KYC.Read.Mongo.Infrastructure.Persistence;
using MongoDB.Bson;
using MongoDB.Driver;

namespace KYC.Read.Mongo.Infrastructure.Monitoring;

/// <summary>
/// One aggregation over the read model's Pending customers (<c>CustomerQueryModel</c>): a count, a count of those
/// Pending since the cutoff or earlier, and the earliest <c>pendingSince</c>. Uses the <c>{status, pendingSince}</c>
/// index, which the first read creates (idempotent), so the cost grows with the Pending customers, not with all of
/// them.
/// </summary>
/// <remarks>
/// <para>A customer projected before <c>pendingSince</c> was recorded counts as Pending but never as stuck (its time is
/// unknown) until its next event re-projects it.</para>
/// <para>A singleton, like the <see cref="NoSqlDbContext"/> it reads through, so the index is ensured once per process.</para>
/// </remarks>
public sealed class PendingCustomerStatisticsReader(NoSqlDbContext readDb) : IPendingCustomerStatisticsReader
{
    public const string IndexName = "status_pendingSince";

    private const string StatusField = "status";
    private const string PendingSinceField = "pendingSince";

    private readonly SemaphoreSlim _indexLock = new(1, 1);
    private volatile bool _indexEnsured;

    public async Task<PendingCustomerStatistics> ReadAsync(DateTime stuckCutoff, CancellationToken cancellationToken)
    {
        var collection = readDb.GetCollection<CustomerQueryModel>().Database
            .GetCollection<BsonDocument>(nameof(CustomerQueryModel));
        await EnsureIndexAsync(collection, cancellationToken).ConfigureAwait(false);

        var hasTime = new BsonDocument("$eq", new BsonArray { new BsonDocument("$type", "$" + PendingSinceField), "date" });
        var isStuck = new BsonDocument("$and", new BsonArray
        {
            hasTime,
            new BsonDocument("$lte", new BsonArray { "$" + PendingSinceField, DateTime.SpecifyKind(stuckCutoff, DateTimeKind.Utc) }),
        });

        var pipeline = new[]
        {
            new BsonDocument("$match", new BsonDocument(StatusField, CustomerQueryModel.Pending)),
            new BsonDocument("$group", new BsonDocument
            {
                { "_id", BsonNull.Value },
                { "pending", new BsonDocument("$sum", 1) },
                { "stuck", new BsonDocument("$sum", new BsonDocument("$cond", new BsonArray { isStuck, 1, 0 })) },
                { "oldest", new BsonDocument("$min", "$" + PendingSinceField) },
            }),
        };

        using var cursor = await collection
            .AggregateAsync<BsonDocument>(pipeline, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        var result = await cursor.FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (result is null)
        {
            return PendingCustomerStatistics.None;
        }

        var oldest = result.GetValue("oldest", BsonNull.Value);
        return new PendingCustomerStatistics(
            result["pending"].ToInt32(),
            result["stuck"].ToInt32(),
            oldest.IsValidDateTime ? oldest.ToUniversalTime() : null);
    }

    private async Task EnsureIndexAsync(IMongoCollection<BsonDocument> collection, CancellationToken cancellationToken)
    {
        if (_indexEnsured)
        {
            return;
        }

        await _indexLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_indexEnsured)
            {
                // Creating an index that already exists with the same keys and name is a no-op.
                var keys = Builders<BsonDocument>.IndexKeys.Ascending(StatusField).Ascending(PendingSinceField);
                await collection.Indexes
                    .CreateOneAsync(new CreateIndexModel<BsonDocument>(keys, new CreateIndexOptions { Name = IndexName }),
                        cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                _indexEnsured = true;
            }
        }
        finally
        {
            _indexLock.Release();
        }
    }
}
