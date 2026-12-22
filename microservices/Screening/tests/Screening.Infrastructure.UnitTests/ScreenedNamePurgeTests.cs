using Mehedi.Core.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Screening.Application.IntegrationEvents;
using Screening.Application.UseCases.Screenings.Retention;
using Screening.Domain.ScreeningChecks;
using Screening.Domain.SeedWork;
using Screening.Infrastructure.Persistence;

namespace Screening.Infrastructure.UnitTests;

/// <summary>The name purge (repository candidates, aggregate transition and background service) on the write model on SQLite.</summary>
public class ScreenedNamePurgeTests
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

    private static async Task SaveAsync(TestWriteStore store, params ScreeningCheck[] checks)
    {
        await using var scope = store.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IScreeningCheckRepository>();
        foreach (var check in checks)
        {
            repository.Add(check);
        }

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private static async Task<ScreeningCheck> LoadAsync(TestWriteStore store, Guid id)
    {
        await using var scope = store.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ScreeningDbContext>().Set<ScreeningCheck>().AsNoTracking().SingleAsync(c => c.Id == id);
    }

    private static ScreenedNamePurgeService Service(TestWriteStore store, int batchSize)
    {
        // The root's scope factory (a singleton), so the service opens its own scopes as in the host.
        IServiceScopeFactory scopes;
        using (var scope = store.CreateScope())
        {
            scopes = scope.ServiceProvider.GetRequiredService<IServiceScopeFactory>();
        }

        return new ScreenedNamePurgeService(
            scopes,
            new StillClock(Now),
            Options.Create(new NameRetentionOptions { BatchSize = batchSize }),
            NullLogger<ScreenedNamePurgeService>.Instance);
    }

    [Fact]
    public async Task Names_older_than_30_days_are_erased_and_everything_else_is_kept()
    {
        await using var store = new TestWriteStore(new ScreeningIntegrationEventMapper());
        var old = Customer("Ivan", "Sanctioned", Now.AddDays(-31));
        var young = Customer("Rahim", "Uddin", Now.AddDays(-29));
        var transfer = ScreeningCheck.ScreenTransfer(
            Guid.CreateVersion7(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Money.Create(100, "BDT"), null, null, Guid.NewGuid(),
            Now.AddDays(-40), Now.AddDays(-40));
        await SaveAsync(store, old, young, transfer);

        var erased = await Service(store, batchSize: 500).RunOnceAsync(CancellationToken.None);

        Assert.Equal(1, erased);
        var purged = await LoadAsync(store, old.Id);
        Assert.Null(purged.ScreenedName);
        Assert.Equal(Now, purged.NameErasedOnUtc);
        Assert.Equal(ScreeningStatus.Flagged, purged.Status);
        Assert.Equal(ReasonCodes.SanctionsMatch, purged.ReasonCode);
        Assert.Equal(old.CustomerId, purged.CustomerId);
        Assert.Equal(old.MatchedSanctionsEntryId, purged.MatchedSanctionsEntryId);
        Assert.Equal(old.MatchScore, purged.MatchScore);
        Assert.Equal(old.ScreenedOnUtc, purged.ScreenedOnUtc);

        var kept = await LoadAsync(store, young.Id);
        Assert.Equal("rahim uddin", kept.ScreenedName);
        Assert.Null(kept.NameErasedOnUtc);
        Assert.Null((await LoadAsync(store, transfer.Id)).NameErasedOnUtc);
    }

    [Fact]
    public async Task A_run_works_through_every_batch_and_a_second_run_changes_nothing()
    {
        await using var store = new TestWriteStore(new ScreeningIntegrationEventMapper());
        var checks = Enumerable.Range(0, 7).Select(day => Customer("Rahim", "Uddin", Now.AddDays(-31 - day))).ToArray();
        await SaveAsync(store, checks);

        Assert.Equal(7, await Service(store, batchSize: 3).RunOnceAsync(CancellationToken.None));
        Assert.Equal(0, await Service(store, batchSize: 3).RunOnceAsync(CancellationToken.None));

        foreach (var check in checks)
        {
            Assert.Null((await LoadAsync(store, check.Id)).ScreenedName);
        }
    }

    [Fact]
    public async Task The_candidates_are_at_most_a_batch_oldest_first()
    {
        await using var store = new TestWriteStore(new ScreeningIntegrationEventMapper());
        var oldest = Customer("Rahim", "Uddin", Now.AddDays(-50));
        var older = Customer("Rahim", "Uddin", Now.AddDays(-40));
        var old = Customer("Rahim", "Uddin", Now.AddDays(-35));
        await SaveAsync(store, old, oldest, older);

        await using var scope = store.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IScreeningCheckRepository>();
        var candidates = await repository.ListHoldingNameScreenedBeforeAsync(Now.AddDays(-30), batchSize: 2);

        Assert.Equal(new[] { oldest.Id, older.Id }, candidates.Select(check => check.Id).ToArray());
    }

    [Fact]
    public async Task The_candidate_filter_selects_exactly_the_checks_the_policy_finds_due()
    {
        // The SQL filter and NameRetentionPolicy.IsDue on the same rows, edges included: exactly 30 days (not due), a
        // tick past (due), a name already erased and a transfer check (never due).
        await using var store = new TestWriteStore(new ScreeningIntegrationEventMapper());
        var policy = NameRetentionPolicy.Default;
        var erased = Customer("Ivan", "Sanctioned", Now.AddDays(-45));
        erased.ForgetName(Now.AddDays(-10));
        var checks = new[]
        {
            Customer("Rahim", "Uddin", Now.AddDays(-90)),
            Customer("Rahim", "Uddin", Now.AddDays(-30).AddTicks(-10)),
            Customer("Rahim", "Uddin", Now.AddDays(-30)),
            Customer("Rahim", "Uddin", Now.AddDays(-29)),
            Customer("Rahim", "Uddin", Now.AddDays(1)),
            erased,
            ScreeningCheck.ScreenTransfer(
                Guid.CreateVersion7(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Money.Create(100, "BDT"), null, null,
                Guid.NewGuid(), Now.AddDays(-60), Now.AddDays(-60)),
        };
        await SaveAsync(store, checks);

        await using var scope = store.CreateScope();
        var candidates = await scope.ServiceProvider.GetRequiredService<IScreeningCheckRepository>()
            .ListHoldingNameScreenedBeforeAsync(policy.ErasableBefore(Now), batchSize: 100);

        var due = checks.Where(check => policy.IsDue(check, Now)).Select(check => check.Id).Order().ToList();
        Assert.Equal(2, due.Count);
        Assert.Equal(due, candidates.Select(check => check.Id).Order().ToList());
    }

    [Fact]
    public async Task A_name_erased_by_someone_else_first_cannot_be_erased_again()
    {
        // Another replica (or a customer deletion) loaded the same check before this run erased it: its save matches
        // nothing (screened_name is the concurrency token), so the first erasure and its time stand.
        await using var store = new TestWriteStore(new ScreeningIntegrationEventMapper());
        var check = Customer("Ivan", "Sanctioned", Now.AddDays(-31));
        await SaveAsync(store, check);

        await using var other = store.CreateScope();
        var stale = await other.ServiceProvider.GetRequiredService<IScreeningCheckRepository>()
            .ListHoldingNameScreenedBeforeAsync(Now.AddDays(-30), batchSize: 10);

        Assert.Equal(1, await Service(store, batchSize: 10).RunOnceAsync(CancellationToken.None));

        Assert.True(Assert.Single(stale).ForgetNameIfDue(NameRetentionPolicy.Default, Now.AddMinutes(5)));
        await Assert.ThrowsAsync<ConcurrencyConflictException>(
            () => other.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync());
        Assert.Equal(Now, (await LoadAsync(store, check.Id)).NameErasedOnUtc);
    }
}
