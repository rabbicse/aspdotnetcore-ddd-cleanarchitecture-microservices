using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using Mehedi.Core.SharedKernel;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wallet.Application.Abstractions;
using Wallet.Application.IntegrationEvents;
using Wallet.Domain.Customers;
using Wallet.Domain.Wallets;
using Wallet.Infrastructure.Persistence;
using Wallet.Infrastructure.Persistence.Reads;

namespace Wallet.Infrastructure.UnitTests;

/// <summary>
/// A single-row read the standby does not have is asked again on the primary (<see cref="StandbyMissFallback"/>): the
/// GET of what a POST just created must not be a 404 because the standby is a little behind. Two SQLite databases
/// stand in for the primary (has the rows) and a lagging standby (does not).
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "xUnit disposes the fields through IAsyncLifetime.DisposeAsync.")]
public sealed class StandbyMissTests : IAsyncLifetime
{
    private readonly TestWriteStore _primary = new(new WalletIntegrationEventMapper());
    private readonly TestWriteStore _standby = new(new WalletIntegrationEventMapper());
    private readonly List<AsyncServiceScope> _scopes = [];
    private readonly ServiceProvider _meters = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private readonly MeterListener _listener = new();
    private readonly List<string?> _misses = [];
    private int _primaryOpened;

    public StandbyMissTests()
    {
        var factory = _meters.GetRequiredService<IMeterFactory>();
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (ReferenceEquals(instrument.Meter.Scope, factory) && instrument.Name == ReadConsistencyMetrics.StandbyMissesName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            foreach (var tag in tags)
            {
                if (tag.Key == "found")
                {
                    _misses.Add(tag.Value as string);
                }
            }
        });
        _listener.Start();
        Metrics = new ReadConsistencyMetrics(factory);
    }

    private ReadConsistencyMetrics Metrics { get; }

    private ReadRoute Route { get; } = new();

    [Fact]
    public async Task A_row_only_the_primary_has_is_read_there_and_the_rest_of_the_request_stays_there()
    {
        var (walletId, customerId) = await OpenWalletAsync(_primary);
        var reads = Store();

        var byCustomer = await reads.GetWalletByCustomerAsync(customerId, CancellationToken.None);
        var byId = await reads.GetWalletAsync(walletId, CancellationToken.None);

        Assert.Equal(walletId, byCustomer?.Id);
        Assert.Equal(walletId, byId?.Id); // from the primary as well: no second miss
        Assert.Equal(ReadSource.Primary, Route.Source);
        Assert.Equal(["true"], _misses);
        Assert.Equal(1, _primaryOpened);
    }

    [Theory]
    [InlineData("wallet")]
    [InlineData("owner")]
    [InlineData("transfer")]
    [InlineData("top-up")]
    [InlineData("withdrawal")]
    public async Task A_row_neither_has_is_a_404_after_one_question_to_the_primary(string what)
    {
        var reads = Store();

        var found = await FindAsync(reads, what, Guid.NewGuid());
        var again = await FindAsync(reads, what, Guid.NewGuid());

        Assert.Null(found);
        Assert.Null(again);
        Assert.Equal(["false"], _misses); // the second read already ran on the primary
        Assert.Equal(1, _primaryOpened);
    }

    [Fact]
    public async Task A_row_the_standby_has_never_touches_the_primary()
    {
        var (walletId, _) = await OpenWalletAsync(_standby);
        var reads = Store();

        var wallet = await reads.GetWalletAsync(walletId, CancellationToken.None);

        Assert.Equal(walletId, wallet?.Id);
        Assert.Equal(ReadSource.Replica, Route.Source);
        Assert.Empty(_misses);
        Assert.Equal(0, _primaryOpened);
    }

    [Fact]
    public async Task Lists_stay_on_the_standby_even_when_empty()
    {
        var reads = Store();

        Assert.Empty(await reads.GetSentTransfersAsync(Guid.NewGuid(), 10, CancellationToken.None));
        Assert.Empty(await reads.GetReceivedTransfersAsync(Guid.NewGuid(), 10, CancellationToken.None));
        Assert.Empty(await reads.GetWithdrawalsAsync(Guid.NewGuid(), 0, 10, CancellationToken.None));
        Assert.Empty(await reads.GetLedgerAsync(Guid.NewGuid(), 10, CancellationToken.None));
        Assert.Equal(ReadSource.Replica, Route.Source);
        Assert.Empty(_misses);
        Assert.Equal(0, _primaryOpened);
    }

    [Fact]
    public async Task A_request_already_on_the_primary_is_not_read_twice()
    {
        Route.ReadFromPrimary(); // its wait for the standby timed out
        var primary = Scope(_primary).ServiceProvider.GetRequiredService<WalletDbContext>();
        var reads = new WalletReadStore(() => primary, Fallback());

        Assert.Null(await reads.GetTopUpAsync(Guid.NewGuid(), CancellationToken.None));
        Assert.Empty(_misses);
        Assert.Equal(0, _primaryOpened);
    }

    [Fact]
    public void Only_a_store_on_a_standby_asks_the_primary_again()
    {
        var withStandby = ReadStoreOf(new Dictionary<string, string?>
        {
            ["ConnectionStrings:WalletReadConnection"] = "Host=standby;Database=wallet",
        });
        var withoutStandby = ReadStoreOf([]);

        Assert.True(withStandby);
        Assert.False(withoutStandby);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var scope in _scopes)
        {
            await scope.DisposeAsync();
        }

        _listener.Dispose();
        await _meters.DisposeAsync();
        await _primary.DisposeAsync();
        await _standby.DisposeAsync();
    }

    // ---- helpers ----------------------------------------------------------------------------------------

    /// <summary>The read store as Wallet.API wires it with a standby: the standby first, the primary after a miss.</summary>
    private WalletReadStore Store()
    {
        var standby = Scope(_standby).ServiceProvider.GetRequiredService<WalletDbContext>();
        return new WalletReadStore(() => standby, Fallback());
    }

    private StandbyMissFallback Fallback() =>
        new(Route, () =>
        {
            _primaryOpened++;
            return Scope(_primary).ServiceProvider.GetRequiredService<WalletDbContext>();
        }, Metrics, NullLogger<StandbyMissFallback>.Instance);

    private AsyncServiceScope Scope(TestWriteStore store)
    {
        var scope = store.CreateScope();
        _scopes.Add(scope);
        return scope;
    }

    private static async Task<object?> FindAsync(WalletReadStore reads, string what, Guid id) => what switch
    {
        "wallet" => await reads.GetWalletAsync(id, CancellationToken.None),
        "owner" => await reads.GetWalletByOwnerAsync($"owner-{id:N}", CancellationToken.None),
        "transfer" => await reads.GetTransferAsync(id, CancellationToken.None),
        "top-up" => await reads.GetTopUpAsync(id, CancellationToken.None),
        "withdrawal" => await reads.GetWithdrawalAsync(id, CancellationToken.None),
        _ => throw new ArgumentOutOfRangeException(nameof(what)),
    };

    private static async Task<(Guid WalletId, Guid CustomerId)> OpenWalletAsync(TestWriteStore store)
    {
        var walletId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        await using var write = store.CreateScope();
        write.ServiceProvider.GetRequiredService<IVerifiedCustomerRepository>()
            .Add(VerifiedCustomer.Record(customerId, DateTime.UtcNow, "owner-1"));
        write.ServiceProvider.GetRequiredService<IWalletRepository>()
            .Add(WalletAccount.Open(walletId, customerId, TimeProvider.System, "owner-1", DateTime.UtcNow));
        await write.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        return (walletId, customerId);
    }

    /// <summary>Whether the API's read store (as registered) would ask the primary after a miss.</summary>
    private static bool ReadStoreOf(Dictionary<string, string?> values)
    {
        values.TryAdd("ConnectionStrings:WalletConnection", "Host=primary;Database=wallet");
        values.TryAdd("ConnectionStrings:Kafka", "localhost:1");
        var services = new ServiceCollection().AddLogging();
        services.AddWalletInfrastructureServices(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();
        return ((WalletReadStore)scope.ServiceProvider.GetRequiredService<IWalletReadStore>()).AsksThePrimaryOnAMiss;
    }
}
