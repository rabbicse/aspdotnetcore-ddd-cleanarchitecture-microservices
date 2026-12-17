using Mehedi.Core.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Screening.Application.UseCases.Screenings.Repositories;
using Screening.Application.UseCases.Screenings.Retention;
using Screening.Domain.ScreeningChecks;
using Screening.Infrastructure.Persistence;

namespace Screening.Infrastructure.IntegrationTests;

/// <summary>
/// The 30-day name purge on a real PostgreSQL: the batched UPDATE, its partial index, and two replicas purging at once
/// (each name erased exactly once, so Debezium sees one change per check).
/// </summary>
[Trait("Category", "Integration")]
public sealed class ScreenedNamePurgeTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly DateTime Now = new(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);

    private sealed class StillClock(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now);
    }

    private static ScreeningCheck Customer(string firstName, string lastName, DateTime screenedOn) =>
        ScreeningCheck.ScreenCustomer(
            Guid.CreateVersion7(), Guid.NewGuid(), ScreenedName.From(firstName, lastName), DemoSanctions.Candidates,
            Guid.NewGuid(), screenedOn, screenedOn);

    private async Task SaveAsync(IEnumerable<ScreeningCheck> checks)
    {
        await using var scope = postgres.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IScreeningCheckRepository>();
        foreach (var check in checks)
        {
            repository.Add(check);
        }

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private ScreenedNamePurgeService Service(DateTime now, int batchSize) => new(
        postgres.Services.GetRequiredService<IServiceScopeFactory>(),
        new StillClock(now),
        Options.Create(new NameRetentionOptions { BatchSize = batchSize }),
        NullLogger<ScreenedNamePurgeService>.Instance);

    // The class shares one database: a test's run also erases older rows other tests left with a name.
    private async Task<int> DueCountAsync(DateTime erasableBefore)
    {
        await using var context = postgres.CreateContext();
        return await context.Set<ScreeningCheck>().CountAsync(check => check.ScreenedName != null && check.ScreenedOnUtc < erasableBefore);
    }

    [Fact]
    public async Task The_migration_creates_the_partial_retention_index()
    {
        await using var context = postgres.CreateContext();

        var definition = await context.Database
            .SqlQueryRaw<string>("SELECT indexdef AS \"Value\" FROM pg_indexes WHERE indexname = 'ix_screening_checks_name_retention'")
            .SingleAsync();

        Assert.Contains("(screened_on_utc)", definition, StringComparison.Ordinal);
        Assert.Contains("WHERE (screened_name IS NOT NULL)", definition, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Due_names_are_erased_in_batches_and_the_outcome_is_kept()
    {
        var now = new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var due = Enumerable.Range(0, 12).Select(i => Customer("Ivan", "Sanctioned", now.AddDays(-31).AddMinutes(-i))).ToList();
        var young = Customer("Rahim", "Uddin", now.AddDays(-29));
        await SaveAsync([.. due, young]);
        var expected = await DueCountAsync(NameRetentionPolicy.Default.ErasableBefore(now)); // 12, plus other tests' old rows

        Assert.Equal(expected, await Service(now, batchSize: 5).RunOnceAsync(CancellationToken.None));
        Assert.True(expected >= 12);
        Assert.Equal(0, await Service(now, batchSize: 5).RunOnceAsync(CancellationToken.None));

        await using var context = postgres.CreateContext();
        var ids = due.Select(check => check.Id).ToList();
        var purged = await context.Set<ScreeningCheck>().AsNoTracking().Where(check => ids.Contains(check.Id)).ToListAsync();
        Assert.All(purged, check =>
        {
            Assert.Null(check.ScreenedName);
            Assert.Equal(now, check.NameErasedOnUtc);
            Assert.Equal(ScreeningStatus.Flagged, check.Status);
            Assert.Equal(ReasonCodes.SanctionsMatch, check.ReasonCode);
            Assert.NotNull(check.MatchedSanctionsEntryId);
            Assert.NotNull(check.MatchScore);
            Assert.NotNull(check.CustomerId);
        });

        var kept = await context.Set<ScreeningCheck>().AsNoTracking().SingleAsync(check => check.Id == young.Id);
        Assert.Equal("rahim uddin", kept.ScreenedName);
        Assert.Null(kept.NameErasedOnUtc);
    }

    [Fact]
    public async Task Two_replicas_purging_at_once_erase_each_name_exactly_once()
    {
        var now = new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var erasableBefore = NameRetentionPolicy.Default.ErasableBefore(now);
        var due = Enumerable.Range(0, 200).Select(i => Customer("Rahim", "Uddin", now.AddDays(-40).AddSeconds(-i))).ToList();
        await SaveAsync(due);
        var expected = await DueCountAsync(erasableBefore); // 200, plus other tests' old rows

        // Both pick the same rows; the loser waits for the winner's row locks and then skips them, because the UPDATE
        // re-checks "screened_name IS NOT NULL" on the committed row. A double write would count a row twice.
        async Task<int> ReplicaAsync(DateTime erasedOn)
        {
            await using var scope = postgres.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IScreeningCheckRepository>()
                .ForgetNamesScreenedBeforeAsync(erasableBefore, erasedOn, batchSize: 1_000);
        }

        var counts = await Task.WhenAll(ReplicaAsync(now), ReplicaAsync(now.AddSeconds(1)));

        Assert.Equal(expected, counts.Sum());
        await using var context = postgres.CreateContext();
        var ids = due.Select(check => check.Id).ToList();
        Assert.Equal(0, await context.Set<ScreeningCheck>().CountAsync(check => ids.Contains(check.Id) && check.ScreenedName != null));
        Assert.Equal(0, await context.Set<ScreeningCheck>().CountAsync(check => ids.Contains(check.Id) && check.NameErasedOnUtc == null));
    }
}
