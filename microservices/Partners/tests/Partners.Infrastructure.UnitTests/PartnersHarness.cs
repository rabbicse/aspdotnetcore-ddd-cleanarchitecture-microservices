using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Mehedi.Mediator;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Partners.Application;
using Partners.Application.Randomness;
using Partners.Infrastructure.Persistence;

namespace Partners.Infrastructure.UnitTests;

/// <summary>Random numbers the test chooses: the queued samples in order, then <see cref="Fallback"/>.</summary>
public sealed class ScriptedBankRandom : BankRandomSource
{
    private readonly Queue<double> _samples = new();

    public double Fallback { get; set; } = 0.99;

    public void Enqueue(params double[] samples)
    {
        foreach (var sample in samples)
        {
            _samples.Enqueue(sample);
        }
    }

    public override double NextSample() => _samples.TryDequeue(out var sample) ? sample : Fallback;
}

/// <summary>The card gateway's random numbers, fixed.</summary>
public sealed class FixedCardRandom : CardRandomSource
{
    public double Sample { get; set; } = 0.99;

    public override double NextSample() => Sample;
}

/// <summary>
/// Partners' application and infrastructure as Partners.Worker wires them, on SQLite in memory and a fake clock:
/// the real handlers, unit of work (with the outbox re-arm), mapper, outbox and inbox.
/// </summary>
public sealed class PartnersHarness : IAsyncDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly ServiceProvider _services;

    public PartnersHarness(double cardDeclineRate = 0, double bankFailureRate = 0.2, double bankDeclineShare = 0.2)
    {
        _connection.Open();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:PartnersConnection"] = "Host=unused;Database=unused;",
            ["Messaging:Outbox:RelayEnabled"] = "false",
            ["Messaging:Consumer:Enabled"] = "false",
            ["Partners:CardGateway:DeclineRate"] = cardDeclineRate.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Partners:Bank:FailureRate"] = bankFailureRate.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Partners:Bank:DeclineShare"] = bankDeclineShare.ToString(System.Globalization.CultureInfo.InvariantCulture),
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(Clock);
        services.AddSingleton<BankRandomSource>(BankRandom);
        services.AddSingleton<CardRandomSource>(CardRandom);
        services.AddApplications();
        services.AddPartnersInfrastructureServices(configuration);
        services.AddPartnersConsumers(configuration);
        services.RemoveAll<DbContextOptions<PartnersDbContext>>();
        services.RemoveAll<IDbContextOptionsConfiguration<PartnersDbContext>>();
        services.AddDbContext<PartnersDbContext>(options => options.UseSqlite(_connection));
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        using var scope = _services.CreateScope();
        scope.ServiceProvider.GetRequiredService<PartnersDbContext>().Database.EnsureCreated();
    }

    public FakeTimeProvider Clock { get; } = new(Start);

    public ScriptedBankRandom BankRandom { get; } = new();

    public FixedCardRandom CardRandom { get; } = new();

    public IServiceProvider Services => _services;

    public async Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request)
    {
        await using var scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    public async Task<List<OutboxMessage>> OutboxAsync()
    {
        await using var scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PartnersDbContext>().Set<OutboxMessage>().AsNoTracking()
            .OrderBy(message => message.Attempts).ToListAsync();
    }

    public async Task<T> QueryAsync<T>(Func<PartnersDbContext, Task<T>> query)
    {
        await using var scope = _services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<PartnersDbContext>());
    }

    /// <summary>Marks every outbox row published, as the relay would.</summary>
    public async Task PublishAllAsync()
    {
        await using var scope = _services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<PartnersDbContext>();
        foreach (var message in await dbContext.Set<OutboxMessage>().ToListAsync())
        {
            message.PublishedOnUtc = Clock.GetUtcNow().UtcDateTime;
            message.Attempts = 1;
        }

        await dbContext.SaveChangesAsync();
    }

    public Task<DispatchOutcome> DispatchAsync(string topic, string eventName, IntegrationEvent @event)
    {
        var serializer = _services.GetRequiredService<IEventSerializer>();
        var message = new IncomingMessage(
            topic,
            @event.EventId.ToString(),
            serializer.Serialize(@event, @event.GetType()),
            new Dictionary<string, string> { [EventHeaders.EventName] = eventName });
        return _services.GetRequiredService<IMessageDispatcher>().DispatchAsync(message, "partners", CancellationToken.None);
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        await _connection.DisposeAsync();
    }
}
