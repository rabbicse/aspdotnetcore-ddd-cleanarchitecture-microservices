using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Payout.Infrastructure.Bank;
using Payout.Infrastructure.Persistence;

namespace Payout.Infrastructure.UnitTests;

/// <summary>
/// The fake bank's durable memory on SQLite in memory: <see cref="FakeBank"/> instances made by
/// <see cref="CreateBank"/> share it, as a restarted (or a second) worker shares the database.
/// </summary>
public sealed class FakeBankDatabase : IAsyncDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly ServiceProvider _services;

    public FakeBankDatabase()
    {
        _connection.Open();
        var services = new ServiceCollection();
        services.AddDbContext<PayoutDbContext>(options => options.UseSqlite(_connection));
        _services = services.BuildServiceProvider();

        using var scope = _services.CreateScope();
        scope.ServiceProvider.GetRequiredService<PayoutDbContext>().Database.EnsureCreated();
        Ledger = new FakeBankLedger(_services.GetRequiredService<IServiceScopeFactory>());
    }

    public FakeBankLedger Ledger { get; }

    /// <summary>The bank's record of a key, as stored.</summary>
    public async Task<FakeBankPayment?> PaymentAsync(Guid idempotencyKey)
    {
        await using var scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PayoutDbContext>().Set<FakeBankPayment>().AsNoTracking()
            .SingleOrDefaultAsync(payment => payment.IdempotencyKey == idempotencyKey);
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        await _connection.DisposeAsync();
    }
}
