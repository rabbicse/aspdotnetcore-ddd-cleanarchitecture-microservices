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
using Payout.Application.UseCases.Payouts.Commands;
using Payout.Application.UseCases.Payouts.Processing;
using Payout.Infrastructure.Bank;
using Payout.Infrastructure.Persistence;
using Payout.Infrastructure.Processing;
using PayoutAggregate = Payout.Domain.Payouts.Payout;

namespace Payout.Infrastructure.IntegrationTests;

/// <summary>Payout.Worker's services (consumer, processor) on the test container, with a fake clock.</summary>
public sealed class PostgresHarness : IAsyncDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);

    private readonly ServiceProvider _services;

    public PostgresHarness(PostgresFixture database, IBankClient bank)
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
        services.AddSingleton(bank);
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

    public Task<DispatchOutcome> DispatchAsync(string eventName, IntegrationEvent @event)
    {
        var serializer = _services.GetRequiredService<IEventSerializer>();
        var message = new IncomingMessage(
            "payout.requests",
            @event.EventId.ToString(),
            serializer.Serialize(@event, @event.GetType()),
            new Dictionary<string, string> { [EventHeaders.EventName] = eventName });
        return _services.GetRequiredService<IMessageDispatcher>().DispatchAsync(message, "payout", CancellationToken.None);
    }

    /// <summary>A new <see cref="FakeBank"/> over the container's database, as a restarted worker gets one.</summary>
    public FakeBank NewFakeBank(FakeBankOptions options, Random? random = null) => new(
        Options.Create(options),
        _services.GetRequiredService<FakeBankLedger>(),
        Clock,
        _services.GetRequiredService<ILogger<FakeBank>>(),
        random);

    public ValueTask DisposeAsync() => _services.DisposeAsync();
}

/// <summary>A bank that accepts everything, after running an optional hook (to act while a call is in flight).</summary>
public sealed class HookedBank(Func<BankPayoutRequest, Task>? onCall = null) : IBankClient
{
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    public async Task<BankPayoutResponse> PayAsync(BankPayoutRequest request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        if (onCall is not null)
        {
            await onCall(request);
        }

        return BankPayoutResponse.Accepted("FB-" + request.IdempotencyKey.ToString("N")[..8]);
    }
}

/// <summary>A bank whose behaviour the test sets at run time (to wrap the real FakeBank, which needs the harness).</summary>
public sealed class DelegatingBank : IBankClient
{
    public Func<BankPayoutRequest, CancellationToken, Task<BankPayoutResponse>>? Handler { get; set; }

    public Task<BankPayoutResponse> PayAsync(BankPayoutRequest request, CancellationToken cancellationToken) =>
        (Handler ?? throw new InvalidOperationException("No bank behaviour set."))(request, cancellationToken);
}
