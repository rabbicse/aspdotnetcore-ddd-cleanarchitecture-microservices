using KYC.Application.Abstractions.Identity;
using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.IntegrationEvents;
using KYC.Application.UseCases.Customers.Projections;
using KYC.Application.UseCases.Customers.Queries;
using KYC.Application.UseCases.Customers.Repositories;
using Mehedi.Application.SharedKernel.Services;
using Mehedi.Core.SharedKernel;
using Mehedi.EventBus;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KYC.Tests.Shared;

/// <summary>
/// The cache-aside race, replayed deterministically: two API replicas and one worker, each with its own services, share
/// one cache server and one read store. A read is held after it has loaded from the store, the worker then projects a
/// verification and invalidates the cache, and only then does the read get to fill the cache with what it loaded.
/// </summary>
internal sealed class CustomerCacheRace : IAsyncDisposable
{
    private readonly ServiceProvider[] _providers;
    private readonly AsyncServiceScope[] _scopes;

    public CustomerCacheRace(Func<ServiceProvider> buildProvider)
    {
        _providers = [buildProvider(), buildProvider(), buildProvider()];
        _scopes = [.. _providers.Select(provider => provider.CreateAsyncScope())];
    }

    public Guid CustomerId { get; } = Guid.NewGuid();

    public GatedCustomerStore Store { get; } = new();

    public async Task<string> ReadCustomerAsync(int replica)
    {
        var handler = new GetCustomerByIdQueryHandler(Store, Cache(replica), SystemCaller.Instance);
        return (await handler.Handle(new GetCustomerByIdQuery(CustomerId), CancellationToken.None)).Value.Status;
    }

    public async Task<string> ReadListAsync(int replica)
    {
        var handler = new GetAllCustomerQueryHandler(Store, Cache(replica));
        var page = await handler.Handle(new GetAllCustomerQuery(), CancellationToken.None);
        return page.Value.Items.Single().Status;
    }

    /// <summary>KYC.Worker: writes the verification to the read store, then invalidates, as after a real event.</summary>
    public Task ProjectVerificationAsync()
    {
        var handler = new CustomerProjectionHandler(
            new NoSnapshot(), [new VerifyProjection(Store)], Cache(2), NullLogger<CustomerProjectionHandler>.Instance);
        var @event = new CustomerVerifiedIntegrationEvent(CustomerId);
        var context = new ConsumeContext
        {
            Message = new IncomingMessage(KycTopics.Customers, "key", ReadOnlyMemory<byte>.Empty, new Dictionary<string, string>()),
            ConsumerName = "kyc-projections",
            EventName = "kyc.customer-verified.v1",
            Event = @event,
            Services = _scopes[2].ServiceProvider,
        };

        return handler.HandleAsync(@event, context, CancellationToken.None);
    }

    public void Seed() => Store.Set(CustomerId, CustomerQueryModel.Pending);

    private ICacheService Cache(int replica) => _scopes[replica].ServiceProvider.GetRequiredService<ICacheService>();

    public async ValueTask DisposeAsync()
    {
        foreach (var scope in _scopes)
        {
            await scope.DisposeAsync();
        }

        foreach (var provider in _providers)
        {
            await provider.DisposeAsync();
        }
    }

    private sealed class NoSnapshot : ICustomerSnapshotReader
    {
        public Task<CustomerSnapshot?> GetAsync(Guid customerId, CancellationToken cancellationToken) =>
            Task.FromResult<CustomerSnapshot?>(null);
    }

    private sealed class VerifyProjection(GatedCustomerStore store) : ICustomerProjection
    {
        public Task ProjectAsync(CustomerProjectionContext context, CancellationToken cancellationToken)
        {
            store.Set(context.CustomerId, "Verified");
            return Task.CompletedTask;
        }
    }
}

/// <summary>A one-customer read store whose next read can be held after it has taken the stored value.</summary>
internal sealed class GatedCustomerStore : ICustomerQueryRepository
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private Guid _id;
    private string _status = CustomerQueryModel.Pending;
    private TaskCompletionSource? _loaded;
    private TaskCompletionSource? _release;

    public void Set(Guid id, string status) => (_id, _status) = (id, status);

    public void HoldNextRead()
    {
        _loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public Task ReadIsHeld => _loaded!.Task.WaitAsync(Patience);

    public void ReleaseRead() => _release!.SetResult();

    private async Task<CustomerQueryModel> LoadAsync()
    {
        var loaded = new CustomerQueryModel(_id, "Ada", "Lovelace", new DateTime(1990, 5, 17), _status);
        if (_loaded is { Task.IsCompleted: false } gate)
        {
            gate.SetResult();
            await _release!.Task.WaitAsync(Patience);
        }

        return loaded;
    }

    public async Task<CustomerQueryModel?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        await LoadAsync();

    public async Task<PagedResult<CustomerQueryModel>> GetCollectionAsync(
        int pageNumber = 1, int pageSize = 100, CancellationToken cancellationToken = default) =>
        new(1, [await LoadAsync()]);

    public Task<PagedResult<CustomerQueryModel>> GetAllCollectionAsync(CancellationToken cancellationToken = default) =>
        GetCollectionAsync(cancellationToken: cancellationToken);

    public Task<CustomerQueryModel?> GetByOwnerAsync(string ownerId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}
