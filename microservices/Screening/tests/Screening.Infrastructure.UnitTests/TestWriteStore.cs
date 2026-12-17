using Mehedi.Core.SharedKernel;
using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Screening.Application.Abstractions;
using Screening.Application.IntegrationEvents;
using Screening.Application.UseCases.Screenings.Repositories;
using Screening.Domain.SeedWork;
using Screening.Infrastructure.Persistence;

namespace Screening.Infrastructure.UnitTests;

/// <summary>A stand-in aggregate: the skeleton has none yet.</summary>
public sealed class TestAggregate : AggregateRoot<Guid>
{
    private TestAggregate() { }

    private TestAggregate(Guid id) : base(id) { }

    public static TestAggregate Create(Guid id)
    {
        var aggregate = new TestAggregate(id);
        aggregate.AddDomainEvent(new TestAggregateCreated(id));
        return aggregate;
    }

    protected override Guid GenerateNewId() => Guid.NewGuid();
}

public sealed record TestAggregateCreated(Guid Id) : BaseDomainEvent(nameof(TestAggregateCreated), Id.ToString());

/// <summary>The real model plus the stand-in aggregate.</summary>
public sealed class TestDbContext(DbContextOptions<TestDbContext> options) : ScreeningDbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<TestAggregate>(builder =>
        {
            builder.ToTable("test_aggregates");
            builder.HasKey(aggregate => aggregate.Id);
            builder.Ignore(aggregate => aggregate.DomainEvents);
        });
    }
}

/// <summary>The write side on SQLite in memory, wired as in production: event bus, outbox, unit of work.</summary>
public sealed class TestWriteStore : IAsyncDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly ServiceProvider _services;

    public TestWriteStore(IIntegrationEventMapper mapper)
    {
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ScreeningDbContext, TestDbContext>(options => options.UseSqlite(_connection));
        services.AddEventBus(bus => bus
            .AddEventsFromAssembly(typeof(ScreeningTopics).Assembly)
            .AddOutbox<ScreeningDbContext>());
        services.AddSingleton(mapper);
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IScreeningCheckRepository, ScreeningCheckRepository>();
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        using var scope = _services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ScreeningDbContext>().Database.EnsureCreated();
    }

    public AsyncServiceScope CreateScope() => _services.CreateAsyncScope();

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        await _connection.DisposeAsync();
    }
}
