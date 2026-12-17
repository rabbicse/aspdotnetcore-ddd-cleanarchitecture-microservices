using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Payout.Application.UseCases.Payouts.Monitoring;
using Payout.Infrastructure.Monitoring;

namespace Payout.Infrastructure.IntegrationTests;

/// <summary>The stuck-payout count on real PostgreSQL (count FILTER, min, grouped by a constant).</summary>
[Collection(PostgresGroup.Name)]
[Trait("Category", "Integration")]
public sealed class PendingPayoutStatisticsTests(PostgresFixture database) : IAsyncLifetime
{
    public Task InitializeAsync() => database.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Without_pending_payouts_the_count_is_empty()
    {
        await using var harness = new PostgresHarness(database, new HookedBank());

        var statistics = await harness.Services.GetRequiredService<PendingPayoutMonitor>().RefreshAsync(CancellationToken.None);

        Assert.Equal(PendingPayoutStatistics.None, statistics);
    }

    [Fact]
    public async Task Counts_pending_stuck_and_unknown_payouts_and_ignores_final_ones()
    {
        await using var harness = new PostgresHarness(database, new HookedBank());
        var oldUnknown = await harness.RequestAsync();     // Start: stuck once 15 minutes have passed
        harness.Clock.Advance(TimeSpan.FromMinutes(1));
        var oldFinal = await harness.RequestAsync();       // old, but succeeded: not counted
        harness.Clock.Advance(TimeSpan.FromMinutes(13));
        await harness.RequestAsync();                      // 2 minutes old at the count
        harness.Clock.Advance(TimeSpan.FromMinutes(2));    // now = Start + 16 min

        await using (var dbContext = database.CreateDbContext())
        {
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE payouts SET outcome_unknown = true, attempts = 7 WHERE id = {oldUnknown.PayoutId}");
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE payouts SET status = 'Succeeded', completed_at = now(), next_attempt_at = NULL WHERE id = {oldFinal.PayoutId}");
        }

        var statistics = await harness.Services.GetRequiredService<PendingPayoutMonitor>().RefreshAsync(CancellationToken.None);

        Assert.Equal(2, statistics.Pending);
        Assert.Equal(1, statistics.Stuck);
        Assert.Equal(1, statistics.OutcomeUnknown);
        Assert.Equal(PostgresHarness.Start.UtcDateTime, statistics.OldestRequestedAt);
        Assert.Equal(DateTimeKind.Utc, statistics.OldestRequestedAt!.Value.Kind);
    }

    [Fact]
    public async Task The_stuck_cutoff_is_inclusive()
    {
        await using var harness = new PostgresHarness(database, new HookedBank());
        await harness.RequestAsync();
        await using var scope = harness.Services.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<IPendingPayoutStatisticsReader>();

        Assert.Equal(1, (await reader.ReadAsync(harness.Now, CancellationToken.None)).Stuck);
        Assert.Equal(0, (await reader.ReadAsync(harness.Now.AddTicks(-10), CancellationToken.None)).Stuck);
    }
}
