using Mehedi.Core.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Screening.Application.Abstractions;
using Screening.Application.Idempotency;
using Screening.Application.IntegrationEvents;
using Screening.Application.UseCases.Sanctions.DTOs;
using Screening.Domain.Sanctions;
using Screening.Infrastructure.Persistence;

namespace Screening.Infrastructure.UnitTests;

/// <summary>sanctions_entries and idempotency_keys on SQLite: the seed, the fingerprint, concurrency and key races.</summary>
public class SanctionsPersistenceTests
{
    private static readonly DateTime Now = new(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task The_demo_list_is_seeded_and_fingerprinted()
    {
        await using var store = new TestWriteStore(new ScreeningIntegrationEventMapper());
        await using var scope = store.CreateScope();
        var repository = new SanctionsEntryRepository(scope.ServiceProvider.GetRequiredService<ScreeningDbContext>());

        var list = await repository.ListAsync(includeRemoved: false, limit: 100);
        var checksum = await repository.GetChecksumAsync();

        Assert.Equal(5, list.Count);
        Assert.Contains(list, entry => entry.Id == DemoSanctions.IvanSanctioned && entry.FullName == "Ivan Sanctioned" && entry.IsActive);
        Assert.Contains(list, entry => entry.Id == DemoSanctions.VictorFrozenAssets && entry.Aliases.SequenceEqual(["Viktor Frozenassets"]));
        Assert.Equal(new SanctionsListChecksum(5, 5), checksum);
    }

    [Fact]
    public async Task Every_change_moves_the_fingerprint()
    {
        await using var store = new TestWriteStore(new ScreeningIntegrationEventMapper());
        var id = Guid.CreateVersion7();

        await using (var scope = store.CreateScope())
        {
            var repository = new SanctionsEntryRepository(scope.ServiceProvider.GetRequiredService<ScreeningDbContext>());
            repository.Add(SanctionsEntry.Create(id, "Anna Watchlist", [], "DEMO", null, Now));
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
            Assert.Equal(new SanctionsListChecksum(6, 6), await repository.GetChecksumAsync());
        }

        await using (var scope = store.CreateScope())
        {
            var repository = new SanctionsEntryRepository(scope.ServiceProvider.GetRequiredService<ScreeningDbContext>());
            var entry = await repository.FindAsync(id);
            entry!.Remove(Now.AddMinutes(1));
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

            // Removed entries still count: the index keeps them, as inactive.
            Assert.Equal(new SanctionsListChecksum(6, 7), await repository.GetChecksumAsync());
            Assert.Equal(5, (await repository.ListAsync(includeRemoved: false, limit: 100)).Count);
            Assert.Equal(6, (await repository.ListAsync(includeRemoved: true, limit: 100)).Count);
        }
    }

    [Fact]
    public async Task Two_concurrent_changes_of_an_entry_cannot_both_commit()
    {
        await using var store = new TestWriteStore(new ScreeningIntegrationEventMapper());
        await using var first = store.CreateScope();
        await using var second = store.CreateScope();
        var mine = await new SanctionsEntryRepository(first.ServiceProvider.GetRequiredService<ScreeningDbContext>()).FindAsync(DemoSanctions.OlgaEmbargo);
        var theirs = await new SanctionsEntryRepository(second.ServiceProvider.GetRequiredService<ScreeningDbContext>()).FindAsync(DemoSanctions.OlgaEmbargo);

        mine!.Update("Olga Embargo", ["Olga Embargova"], "DEMO", null, Now);
        await first.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        theirs!.Remove(Now);

        await Assert.ThrowsAsync<ConcurrencyConflictException>(
            () => second.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync());
    }

    [Fact]
    public async Task A_key_stored_twice_is_an_idempotency_conflict()
    {
        await using var store = new TestWriteStore(new ScreeningIntegrationEventMapper());
        await using (var scope = store.CreateScope())
        {
            new EfIdempotencyStore(scope.ServiceProvider.GetRequiredService<ScreeningDbContext>())
                .Add(IdempotencyRecord.Completed("k", "h", Guid.NewGuid(), 201, "{}", Now, TimeSpan.FromHours(24)));
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await using var racing = store.CreateScope();
        new EfIdempotencyStore(racing.ServiceProvider.GetRequiredService<ScreeningDbContext>())
            .Add(IdempotencyRecord.Completed("k", "h", Guid.NewGuid(), 201, "{}", Now, TimeSpan.FromHours(24)));

        await Assert.ThrowsAsync<IdempotencyKeyConflictException>(
            () => racing.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync());
    }

    [Fact]
    public async Task Expired_keys_are_deleted_in_batches()
    {
        await using var store = new TestWriteStore(new ScreeningIntegrationEventMapper());
        await using var scope = store.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ScreeningDbContext>();
        var keys = new EfIdempotencyStore(context);
        keys.Add(IdempotencyRecord.Completed("old-1", "h", null, 201, "{}", Now.AddHours(-30), TimeSpan.FromHours(24)));
        keys.Add(IdempotencyRecord.Completed("old-2", "h", null, 201, "{}", Now.AddHours(-25), TimeSpan.FromHours(24)));
        keys.Add(IdempotencyRecord.Completed("fresh", "h", null, 201, "{}", Now, TimeSpan.FromHours(24)));
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        Assert.Equal(1, await keys.DeleteExpiredAsync(Now, batchSize: 1, CancellationToken.None));
        Assert.Equal(1, await keys.DeleteExpiredAsync(Now, batchSize: 10, CancellationToken.None));
        Assert.Equal(0, await keys.DeleteExpiredAsync(Now, batchSize: 10, CancellationToken.None));
        Assert.Equal(["fresh"], await context.Set<IdempotencyRecord>().AsNoTracking().Select(record => record.Key).ToListAsync());
    }
}
