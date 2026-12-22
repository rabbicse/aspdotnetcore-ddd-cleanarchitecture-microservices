using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Mehedi.Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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

namespace Payout.Infrastructure.IntegrationTests;

/// <summary>
/// Payout.Worker's services (consumers, processor) on the test container, with a fake clock. The test plays the bank:
/// it reads the requests from the outbox and answers through <see cref="AnswerAsync"/>.
/// </summary>
public sealed class PostgresHarness : IAsyncDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);

    private readonly ServiceProvider _services;

    public PostgresHarness(PostgresFixture database)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:PayoutConnection"] = database.ConnectionString,
            ["Messaging:Outbox:RelayEnabled"] = "false",
            ["Messaging:Consumer:Enabled"] = "false",
            ["Payout:Processor:Enabled"] = "false",
            ["Payout:Processor:MaxAttempts"] = "3",
            ["Payout:Processor:Jitter"] = "0",
            ["Payout:Processor:BankTimeout"] = "00:00:05",
            ["Payout:Processor:Lease"] = "00:00:30",
            ["Payout:Monitoring:Enabled"] = "false",
            ["Payout:Monitoring:StuckAfter"] = "00:15:00",
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(Clock);
        services.AddApplications();
        services.AddPayoutInfrastructureServices(configuration);
        services.AddPayoutConsumers(configuration);
        services.AddPayoutProcessor(configuration);
        services.AddPayoutMonitoring(configuration);
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    public FakeTimeProvider Clock { get; } = new(Start);

    public IServiceProvider Services => _services;

    public DateTime Now => Clock.GetUtcNow().UtcDateTime;

    public PayoutProcessor Processor(string processorId) => new(
        _services.GetRequiredService<IServiceScopeFactory>(),
        _services.GetRequiredService<IOptions<PayoutProcessingOptions>>(),
        Clock,
        _services.GetRequiredService<ILogger<PayoutProcessor>>(),
        processorId);

    public async Task<RequestPayoutResult> RequestAsync(string beneficiaryRef = "OK-1", Guid? withdrawalId = null)
    {
        await using var scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(
            new RequestPayoutCommand(withdrawalId ?? Guid.NewGuid(), Guid.NewGuid(), 25_000, "BDT", beneficiaryRef));
    }

    public async Task<IReadOnlyList<PayoutClaim>> ClaimAsync(string processorId, int maxCount, DateTime? now = null)
    {
        await using var scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IPayoutClaimStore>()
            .ClaimDueAsync(processorId, maxCount, TimeSpan.FromSeconds(30), now ?? Now, CancellationToken.None);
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

    public Task<DispatchOutcome> DispatchAsync(string eventName, IntegrationEvent @event, string topic = PayoutTopics.PayoutRequests)
    {
        var serializer = _services.GetRequiredService<IEventSerializer>();
        var message = new IncomingMessage(
            topic,
            @event.EventId.ToString(),
            serializer.Serialize(@event, @event.GetType()),
            new Dictionary<string, string> { [EventHeaders.EventName] = eventName });
        return _services.GetRequiredService<IMessageDispatcher>().DispatchAsync(message, "payout", CancellationToken.None);
    }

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

    public ValueTask DisposeAsync() => _services.DisposeAsync();
}
