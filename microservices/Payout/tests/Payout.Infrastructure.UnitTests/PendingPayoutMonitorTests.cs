using Payout.Application.Abstractions.Bank;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Payout.Application.UseCases.Payouts.Monitoring;
using Payout.Application.UseCases.Payouts.Processing;
using Payout.Infrastructure.Monitoring;
using Payout.Infrastructure.Observability;

namespace Payout.Infrastructure.UnitTests;

/// <summary>
/// The stuck-payout metrics: the count of pending payouts (SQLite here, PostgreSQL in the integration tests) and the
/// gauges that report it. StuckAfter is 15 minutes, the interval 30 seconds (<see cref="ProcessorHarness"/>).
/// </summary>
public sealed class PendingPayoutMonitorTests
{
    [Fact]
    public async Task Without_payouts_everything_is_zero()
    {
        await using var harness = new ProcessorHarness();
        var monitor = harness.Services.GetRequiredService<PendingPayoutMonitor>();

        Assert.Null(monitor.Latest);
        Assert.Equal(PendingPayoutStatistics.None, await monitor.RefreshAsync(CancellationToken.None));

        var gauges = Collect(harness);
        Assert.Equal(0, gauges[PendingPayoutMonitor.PendingCountName]);
        Assert.Equal(0, gauges[PendingPayoutMonitor.StuckCountName]);
        Assert.Equal(0, gauges[PendingPayoutMonitor.OldestAgeName]);
        Assert.Equal(900, gauges[PendingPayoutMonitor.StuckThresholdName]);
    }

    [Fact]
    public async Task Counts_pending_payouts_older_than_StuckAfter_as_stuck_and_ignores_final_ones()
    {
        // The first payout's request is out and unanswered: its outcome is unknown, so it stays pending.
        await using var harness = new ProcessorHarness();
        var monitor = harness.Services.GetRequiredService<PendingPayoutMonitor>();

        var unknown = await harness.RequestAsync("OK-unknown");
        Assert.Equal([PayoutAttemptOutcome.Requested], await harness.Processor().ProcessDueAsync(CancellationToken.None));

        harness.Clock.Advance(TimeSpan.FromMinutes(10));
        var recent = await harness.RequestAsync("OK-recent");
        harness.Clock.Advance(TimeSpan.FromMinutes(5)); // the first one is exactly 15 minutes old now: stuck
        var fresh = await harness.RequestAsync("OK-new");

        var statistics = await monitor.RefreshAsync(CancellationToken.None);

        Assert.Equal(3, statistics.Pending);
        Assert.Equal(1, statistics.Stuck);
        Assert.Equal(1, statistics.OutcomeUnknown);
        Assert.Equal(ProcessorHarness.Start.UtcDateTime, statistics.OldestRequestedAt);

        var gauges = Collect(harness);
        Assert.Equal(3, gauges[PendingPayoutMonitor.PendingCountName]);
        Assert.Equal(1, gauges[PendingPayoutMonitor.StuckCountName]);
        Assert.Equal(1, gauges[PendingPayoutMonitor.OutcomeUnknownCountName]);
        Assert.Equal(900, gauges[PendingPayoutMonitor.OldestAgeName]);

        // The bank accepts every request from now on: final payouts no longer count.
        harness.Clock.Advance(TimeSpan.FromMinutes(1));
        var outcomes = await harness.Processor().ProcessDueAsync(CancellationToken.None);
        Assert.Equal(3, outcomes.Count); // the first one's deadline has passed (a timeout), the others start
        await harness.AnswerAsync(unknown.PayoutId, 1, BankOutcome.Accepted);
        await harness.AnswerAsync(recent.PayoutId, 1, BankOutcome.Accepted);
        await harness.AnswerAsync(fresh.PayoutId, 1, BankOutcome.Accepted);

        Assert.Equal(PendingPayoutStatistics.None, await monitor.RefreshAsync(CancellationToken.None));
    }

    [Fact]
    public async Task The_oldest_age_grows_between_counts_and_a_stale_count_is_not_reported()
    {
        await using var harness = new ProcessorHarness();
        var monitor = harness.Services.GetRequiredService<PendingPayoutMonitor>();
        await harness.RequestAsync();
        await monitor.RefreshAsync(CancellationToken.None);

        harness.Clock.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(20, Collect(harness)[PendingPayoutMonitor.OldestAgeName]);

        // Five intervals (2.5 minutes) without a successful count: the gauges report nothing rather than old numbers.
        harness.Clock.Advance(TimeSpan.FromMinutes(3));
        var gauges = Collect(harness);
        Assert.False(gauges.ContainsKey(PendingPayoutMonitor.PendingCountName));
        Assert.False(gauges.ContainsKey(PendingPayoutMonitor.StuckCountName));
        Assert.False(gauges.ContainsKey(PendingPayoutMonitor.OldestAgeName));
        Assert.True(gauges.ContainsKey(PendingPayoutMonitor.StuckThresholdName));
    }

    [Fact]
    public async Task The_hosted_monitor_counts_on_start()
    {
        await using var harness = new ProcessorHarness();
        await harness.RequestAsync();
        var monitor = harness.Services.GetRequiredService<PendingPayoutMonitor>();

        await monitor.StartAsync(CancellationToken.None);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (monitor.Latest is null && DateTime.UtcNow < deadline)
            {
                await Task.Delay(20);
            }

            Assert.Equal(1, monitor.Latest?.Pending);
        }
        finally
        {
            await monitor.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>One observation of the Payout meter's gauges of this harness's monitor.</summary>
    private static Dictionary<string, double> Collect(ProcessorHarness harness)
    {
        var meterFactory = harness.Services.GetRequiredService<IMeterFactory>();
        var values = new Dictionary<string, double>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            // The harness's own meter factory: other tests' monitors (running in parallel) stay out.
            if (instrument.Meter.Name == ObservabilityExtensions.MeterName && instrument.Meter.Scope == meterFactory)
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<int>((instrument, value, _, _) => values[instrument.Name] = value);
        listener.SetMeasurementEventCallback<double>((instrument, value, _, _) => values[instrument.Name] = value);
        listener.Start();
        listener.RecordObservableInstruments();
        return values;
    }
}
