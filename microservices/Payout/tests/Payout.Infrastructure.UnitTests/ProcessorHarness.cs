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
using Payout.Application.IntegrationEvents;
using Payout.Application.UseCases.Payouts.Answers;
using Payout.Application.UseCases.Payouts.Commands;
using Payout.Application.UseCases.Payouts.Processing;
using Payout.Domain.Payouts;
using Payout.Infrastructure.Persistence;
using Payout.Infrastructure.Processing;
using PayoutAggregate = Payout.Domain.Payouts.Payout;

namespace Payout.Infrastructure.UnitTests;

/// <summary>
/// Payout.Worker's processing wired as in production (application, infrastructure, processor), with SQLite in memory
/// for PostgreSQL and a fake clock. The bank is played by the test: it reads the requests from the outbox and answers
/// through <see cref="AnswerAsync"/>, as the consumer of <c>partners.bank-payment-results</c> does. Retry policy:
/// 3 attempts, 2 s doubling, no jitter; answer timeout (BankTimeout) 5 s; lease 30 s.
/// </summary>
public sealed class ProcessorHarness : IAsyncDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly ServiceProvider _services;

    /// <param name="settings">Overrides of the settings below (e.g. <c>Payout:Processor:MaxAttempts</c>).</param>
    public ProcessorHarness(IReadOnlyDictionary<string, string?>? settings = null)
    {
        _connection.Open();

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
            ["Payout:Monitoring:Enabled"] = "false",
            ["Payout:Monitoring:StuckAfter"] = "00:15:00",
            ["Payout:Monitoring:Interval"] = "00:00:30",
        }).AddInMemoryCollection(settings ?? new Dictionary<string, string?>()).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(Clock);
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

    public IServiceProvider Services => _services;

    /// <summary>A processor with its own id, over the shared database (competing workers).</summary>
    public PayoutProcessor Processor(string processorId = "processor-1") => new(
        _services.GetRequiredService<IServiceScopeFactory>(),
        _services.GetRequiredService<IOptions<PayoutProcessingOptions>>(),
        Clock,
        _services.GetRequiredService<ILogger<PayoutProcessor>>(),
        processorId);

    /// <summary>Records a payout as the consumer does.</summary>
    public async Task<RequestPayoutResult> RequestAsync(
        string beneficiaryRef = "OK-0001", Guid? withdrawalId = null, long amount = 25_000)
    {
        await using var scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(
            new RequestPayoutCommand(withdrawalId ?? Guid.NewGuid(), Guid.NewGuid(), amount, "BDT", beneficiaryRef));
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

    /// <summary>The bank requests staged so far (topic <c>partners.bank-payment-requests</c>), by attempt.</summary>
    public async Task<List<OutboxMessage>> BankRequestsAsync() =>
        [.. (await OutboxAsync())
            .Where(message => message.Topic == PayoutTopics.BankPaymentRequests)
            .OrderBy(AttemptOf)];

    /// <summary>The <c>attempt</c> of a bank request.</summary>
    public static int AttemptOf(OutboxMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        using var payload = System.Text.Json.JsonDocument.Parse(message.Payload);
        return payload.RootElement.GetProperty("attempt").GetInt32();
    }

    /// <summary>The outcomes staged so far (topic <c>payout.results</c>).</summary>
    public async Task<List<OutboxMessage>> ResultsAsync() =>
        [.. (await OutboxAsync()).Where(message => message.Topic == PayoutTopics.Results)];

    /// <summary>The bank's answer, recorded as the consumer of <c>partners.bank-payment-results</c> does.</summary>
    public async Task<BankAnswerResult> AnswerAsync(Guid payoutId, int attempt, BankOutcome outcome, string? detail = null)
    {
        await using var scope = _services.CreateAsyncScope();
        detail ??= outcome switch
        {
            BankOutcome.Accepted => "FB-" + payoutId.ToString("N")[..8],
            BankOutcome.Declined => BankErrorCodes.AccountClosed,
            _ => BankErrorCodes.Unavailable,
        };
        return await scope.ServiceProvider.GetRequiredService<ISender>()
            .Send(new RecordBankAnswerCommand(payoutId, attempt, outcome, detail));
    }

    /// <summary>One processor round, expected to touch exactly one payout.</summary>
    public async Task<PayoutAttemptOutcome> RoundAsync(PayoutProcessor? processor = null) =>
        Assert.Single(await (processor ?? Processor()).ProcessDueAsync(CancellationToken.None));

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        await _connection.DisposeAsync();
    }
}
