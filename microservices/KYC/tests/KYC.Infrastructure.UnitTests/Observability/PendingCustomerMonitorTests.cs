using System.Diagnostics.Metrics;
using KYC.Application.UseCases.Customers.Monitoring;
using KYC.Infrastructure.UnitTests.Analytics;
using KYC.Observability.Infrastructure;
using KYC.Observability.Infrastructure.Monitoring;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace KYC.Infrastructure.UnitTests.Observability;

public sealed class PendingCustomerMonitorTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    private readonly SettableClock _clock = new(Now);
    private readonly IPendingCustomerStatisticsReader _reader = Substitute.For<IPendingCustomerStatisticsReader>();
    private readonly ServiceProvider _meters = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private readonly MeterListener _listener = new();
    private readonly Dictionary<string, double> _measured = [];
    private readonly PendingCustomerMonitor _monitor;

    public PendingCustomerMonitorTests()
    {
        _monitor = new PendingCustomerMonitor(
            _reader, Options.Create(new PendingCustomerMonitoringOptions()), _meters.GetRequiredService<IMeterFactory>(),
            _clock, NullLogger<PendingCustomerMonitor>.Instance);

        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == "KYC")
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<int>((instrument, value, _, _) => _measured[instrument.Name] = value);
        _listener.SetMeasurementEventCallback<double>((instrument, value, _, _) => _measured[instrument.Name] = value);
        _listener.Start();
    }

    public void Dispose()
    {
        _listener.Dispose();
        _monitor.Dispose();
        _meters.Dispose();
    }

    [Fact]
    public async Task The_gauges_report_the_latest_count_and_age_the_oldest_to_the_export()
    {
        _reader.ReadAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new PendingCustomerStatistics(3, 1, Now.UtcDateTime.AddMinutes(-20)));

        _listener.RecordObservableInstruments();
        Assert.DoesNotContain(PendingCustomerMonitor.StuckName, _measured.Keys); // nothing before the first count
        Assert.Equal(900, _measured[PendingCustomerMonitor.ThresholdName]);

        var statistics = await _monitor.RefreshAsync(CancellationToken.None);
        _clock.Now = Now.AddSeconds(10);
        _listener.RecordObservableInstruments();

        Assert.Equal(new PendingCustomerStatistics(3, 1, Now.UtcDateTime.AddMinutes(-20)), statistics);
        Assert.Equal(3, _measured[PendingCustomerMonitor.PendingName]);
        Assert.Equal(1, _measured[PendingCustomerMonitor.StuckName]);
        Assert.Equal(1_210, _measured[PendingCustomerMonitor.OldestAgeName]);
        Assert.Equal(900, _measured[PendingCustomerMonitor.ThresholdName]);
    }

    [Fact]
    public async Task Customers_pending_since_the_stuck_threshold_are_asked_for()
    {
        _reader.ReadAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(PendingCustomerStatistics.None);

        await _monitor.RefreshAsync(CancellationToken.None);

        await _reader.Received(1).ReadAsync(Now.UtcDateTime.AddMinutes(-15), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Without_pending_customers_the_counts_and_the_age_are_zero()
    {
        _reader.ReadAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(PendingCustomerStatistics.None);

        await _monitor.RefreshAsync(CancellationToken.None);
        _listener.RecordObservableInstruments();

        Assert.Equal(0, _measured[PendingCustomerMonitor.PendingName]);
        Assert.Equal(0, _measured[PendingCustomerMonitor.StuckName]);
        Assert.Equal(0, _measured[PendingCustomerMonitor.OldestAgeName]);
    }

    [Fact]
    public async Task A_count_older_than_five_intervals_is_not_reported()
    {
        _reader.ReadAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(new PendingCustomerStatistics(1, 1, Now.UtcDateTime.AddHours(-1)));
        await _monitor.RefreshAsync(CancellationToken.None);

        // MongoDB went away: the next counts fail and the last one ages out.
        _reader.ReadAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).ThrowsAsync(new TimeoutException("mongo down"));
        await Assert.ThrowsAsync<TimeoutException>(() => _monitor.RefreshAsync(CancellationToken.None));
        _clock.Now = Now.AddMinutes(3);
        _listener.RecordObservableInstruments();

        Assert.DoesNotContain(PendingCustomerMonitor.StuckName, _measured.Keys);
        Assert.DoesNotContain(PendingCustomerMonitor.OldestAgeName, _measured.Keys);
        Assert.True(_measured.ContainsKey(PendingCustomerMonitor.ThresholdName));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void The_monitor_runs_unless_switched_off(string? enabled, bool hosted)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Monitoring:PendingCustomers:Enabled"] = enabled })
            .Build();
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(_reader);
        services.AddPendingCustomerMonitor(configuration);
        using var provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<PendingCustomerMonitor>());
        Assert.Equal(hosted, provider.GetServices<IHostedService>().Any(service => service is PendingCustomerMonitor));
    }

    [Fact]
    public void A_non_positive_threshold_is_refused()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Monitoring:PendingCustomers:StuckAfter"] = "00:00:00" })
            .Build();
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(_reader);
        services.AddPendingCustomerMonitor(configuration);
        using var provider = services.BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<PendingCustomerMonitoringOptions>>().Value);
    }
}
