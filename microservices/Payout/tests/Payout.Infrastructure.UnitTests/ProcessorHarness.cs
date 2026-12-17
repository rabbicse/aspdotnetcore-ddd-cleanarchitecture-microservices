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
using Payout.Infrastructure.Bank;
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

    /// <param name="bank">The bank; none means the real <see cref="FakeBank"/>.</param>
    /// <param name="settings">Overrides of the settings below (e.g. <c>Payout:Processor:MaxAttempts</c>).</param>
    public ProcessorHarness(IBankClient? bank = null, IReadOnlyDictionary<string, string?>? settings = null)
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
            ["Payout:Monitoring:Enabled"] = "false",
            ["Payout:Monitoring:StuckAfter"] = "00:15:00",
            ["Payout:Monitoring:Interval"] = "00:00:30",
        }).AddInMemoryCollection(settings ?? new Dictionary<string, string?>()).Build();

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
        services.AddPayoutMonitoring(configuration);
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

    /// <summary>
    /// A new <see cref="FakeBank"/> over the harness's database, as a restarted worker gets one: it shares the durable
    /// memory (<c>fake_bank.payments</c>) and nothing else.
    /// </summary>
    public FakeBank NewFakeBank(FakeBankOptions? options = null) => new(
        Options.Create(options ?? new FakeBankOptions { FailureRate = 0, Latency = TimeSpan.Zero }),
        _services.GetRequiredService<FakeBankLedger>(),
        Clock,
        _services.GetRequiredService<ILogger<FakeBank>>());

    /// <summary>The fake bank's record of a key.</summary>
    public async Task<FakeBankPayment?> BankPaymentAsync(Guid idempotencyKey)
    {
        await using var scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PayoutDbContext>().Set<FakeBankPayment>().AsNoTracking()
            .SingleOrDefaultAsync(payment => payment.IdempotencyKey == idempotencyKey);
    }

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
