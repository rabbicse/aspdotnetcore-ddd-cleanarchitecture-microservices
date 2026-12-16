using Mehedi.EventBus.Outbox;
using Mehedi.Mediator;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Payout.Application;
using Payout.Application.Abstractions.Bank;
using Payout.Application.UseCases.Payouts.Commands;
using Payout.Application.UseCases.Payouts.Processing;
using Payout.Infrastructure.Persistence;
using Payout.Infrastructure.Processing;
using PayoutAggregate = Payout.Domain.Payouts.Payout;

namespace Payout.Infrastructure.UnitTests;

/// <summary>
/// Payout.Worker's processing wired as in production (application, infrastructure, processor), with SQLite in memory
/// for PostgreSQL, a fake clock and a scripted bank. Retry policy: 3 attempts, 2 s doubling, no jitter; bank timeout
/// 5 s; lease 30 s.
/// </summary>
public sealed class ProcessorHarness : IAsyncDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly ServiceProvider _services;

    public ProcessorHarness(IBankClient? bank = null)
    {
        _connection.Open();
        Bank = bank;

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:PayoutConnection"] = "Host=unused;Database=unused",
            ["Messaging:Outbox:RelayEnabled"] = "false",
            ["Payout:Processor:Enabled"] = "false",
            ["Payout:Processor:MaxAttempts"] = "3",
            ["Payout:Processor:BaseDelay"] = "00:00:02",
            ["Payout:Processor:MaxDelay"] = "00:01:00",
            ["Payout:Processor:Jitter"] = "0",
            ["Payout:Processor:BankTimeout"] = "00:00:05",
            ["Payout:Processor:Lease"] = "00:00:30",
            ["Payout:Processor:BatchSize"] = "10",
            // The FakeBank waits on the (fake) clock: no latency, or a call would wait for the test to advance it.
            ["Payout:FakeBank:Latency"] = "00:00:00",
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(Clock);
        if (bank is not null)
        {
            services.AddSingleton(bank);
        }

        services.AddApplications();
        services.AddPayoutInfrastructureServices(configuration);
        services.AddPayoutProcessor(configuration);
        services.RemoveAll<DbContextOptions<PayoutDbContext>>();
        services.RemoveAll<IDbContextOptionsConfiguration<PayoutDbContext>>();
        services.AddDbContext<PayoutDbContext>(options => options.UseSqlite(_connection));

        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        using var scope = _services.CreateScope();
        scope.ServiceProvider.GetRequiredService<PayoutDbContext>().Database.EnsureCreated();
    }

    public FakeTimeProvider Clock { get; } = new(Start);

    public IBankClient? Bank { get; }

    public IServiceProvider Services => _services;

    /// <summary>A processor with its own id, over the shared database (competing workers).</summary>
    public PayoutProcessor Processor(string processorId = "processor-1") => new(
        _services.GetRequiredService<IServiceScopeFactory>(),
        _services.GetRequiredService<IOptions<PayoutProcessingOptions>>(),
        Clock,
        _services.GetRequiredService<ILogger<PayoutProcessor>>(),
        processorId);

    /// <summary>Records a payout as the consumer does.</summary>
    public async Task<RequestPayoutResult> RequestAsync(string beneficiaryRef = "OK-0001", Guid? withdrawalId = null)
    {
        await using var scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(
            new RequestPayoutCommand(withdrawalId ?? Guid.NewGuid(), Guid.NewGuid(), 25_000, "BDT", beneficiaryRef));
    }

    public async Task<PayoutAggregate> LoadAsync(Guid payoutId)
    {
        await using var scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PayoutDbContext>().Payouts.AsNoTracking()
            .SingleAsync(payout => payout.Id == payoutId);
    }

    public async Task<List<OutboxMessage>> OutboxAsync()
    {
        await using var scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PayoutDbContext>().Set<OutboxMessage>().AsNoTracking().ToListAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        await _connection.DisposeAsync();
    }
}
