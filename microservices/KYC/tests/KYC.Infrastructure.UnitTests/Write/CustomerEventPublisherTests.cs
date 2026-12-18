using System.Text.Json;
using KYC.Application.UseCases.Customers.IntegrationEvents;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.ValueObjects;
using KYC.Write.Infrastructure.EventSourcing;
using KYC.Write.Infrastructure.EventSourcing.Publishing;
using KYC.Write.Infrastructure.Persistence;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace KYC.Infrastructure.UnitTests.Write;

/// <summary>
/// The publisher (ADR 0006) turns stored customer events into the same integration events as before, staged in the
/// outbox with the stored event's id, and moves its checkpoint in the same transaction, fenced by its lease.
/// </summary>
public sealed class CustomerEventPublisherTests : IAsyncLifetime
{
    private const string Subscription = "kyc-customer-events";
    private EventSourcedWriteSide _side = null!;

    public async Task InitializeAsync() => _side = await EventSourcedWriteSide.CreateAsync();

    public async Task DisposeAsync() => await _side.DisposeAsync();

    private CustomerEventPublisher Publisher => _side.Services.GetRequiredService<CustomerEventPublisher>();

    private async Task<List<OutboxMessage>> OutboxAsync()
    {
        await using var scope = _side.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Set<OutboxMessage>().AsNoTracking().ToListAsync();
    }

    private async Task<SubscriptionCheckpoint> CheckpointAsync()
    {
        await using var scope = _side.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().SubscriptionCheckpoints.AsNoTracking()
            .SingleAsync(c => c.Name == Subscription);
    }

    /// <summary>Creates the checkpoint and gives this publisher the lease, as its loop does before subscribing.</summary>
    private async Task LeaseAsync(string owner)
    {
        await using var scope = _side.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await CustomerEventPublisher.EnsureCheckpointAsync(db, _side.Store, Subscription, _side.Clock, CancellationToken.None);
        await db.SubscriptionCheckpoints.Where(c => c.Name == Subscription)
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.LeaseOwner, owner).SetProperty(c => c.LeaseUntil, DateTime.MaxValue));
    }

    private async Task PublishAllAsync()
    {
        await LeaseAsync(Publisher.LeaseOwner);
        foreach (var stored in _side.Store.All)
        {
            await Publisher.PublishAsync(stored, CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_new_checkpoint_starts_at_the_end_of_the_store_so_earlier_events_are_not_published_again()
    {
        await _side.SaveNewAsync(EventSourcedWriteSide.NewCustomer());
        var end = await _side.Store.ReadEndPositionAsync(CancellationToken.None);

        await using var scope = _side.Services.CreateAsyncScope();
        await CustomerEventPublisher.EnsureCheckpointAsync(
            scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(), _side.Store, Subscription, _side.Clock, CancellationToken.None);
        await CustomerEventPublisher.EnsureCheckpointAsync(
            scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(), _side.Store, Subscription, _side.Clock, CancellationToken.None);

        Assert.Equal(end, (await CheckpointAsync()).Position);
    }

    [Fact]
    public async Task Each_event_is_staged_as_the_same_integration_event_with_the_stored_event_id_and_the_checkpoint_moves()
    {
        var customer = EventSourcedWriteSide.NewCustomer("owner-1");
        var createdId = customer.DomainEvents.Single().EventId;
        await _side.SaveNewAsync(customer);
        await _side.ChangeAsync(customer.Id, c => c.Verify(TimeProvider.System));

        await PublishAllAsync();

        var outbox = (await OutboxAsync()).OrderBy(m => m.OccurredOnUtc).ToList();
        Assert.Equal(["kyc.customer-created.v1", "kyc.customer-verified.v1"], outbox.Select(m => m.EventName));
        Assert.All(outbox, m => Assert.Equal(KycTopics.Customers, m.Topic));
        Assert.All(outbox, m => Assert.Equal(customer.Id.ToString(), m.Key));
        Assert.Equal(createdId, outbox[0].Id);

        // The payload is the integration event's contract: the owner only in the verification.
        using var created = JsonDocument.Parse(outbox[0].Payload);
        Assert.False(created.RootElement.TryGetProperty("ownerId", out _));
        Assert.Equal("Ada", created.RootElement.GetProperty("firstName").GetString());
        using var verified = JsonDocument.Parse(outbox[1].Payload);
        Assert.Equal("owner-1", verified.RootElement.GetProperty("ownerId").GetString());

        Assert.Equal(_side.Store.All[^1].Position, (await CheckpointAsync()).Position);
    }

    [Fact]
    public async Task Publishing_the_same_event_again_stages_it_once()
    {
        await _side.SaveNewAsync(EventSourcedWriteSide.NewCustomer());

        await PublishAllAsync();
        await PublishAllAsync();

        Assert.Single(await OutboxAsync());
    }

    [Fact]
    public async Task Internal_events_move_the_checkpoint_and_stage_nothing()
    {
        var customer = EventSourcedWriteSide.NewCustomer();
        await _side.SaveNewAsync(customer);
        await _side.ChangeAsync(customer.Id, c => c.RequestDocumentUpload(KYC.Domain.Enums.DocumentKind.Selfie, "image/png", 5, TimeProvider.System));

        await PublishAllAsync();

        Assert.Equal(["kyc.customer-created.v1"], (await OutboxAsync()).Select(m => m.EventName));
        Assert.Equal(_side.Store.All[^1].Position, (await CheckpointAsync()).Position);
    }

    [Fact]
    public async Task A_publisher_without_the_lease_stages_nothing()
    {
        await _side.SaveNewAsync(EventSourcedWriteSide.NewCustomer());
        await LeaseAsync("another-replica");

        await Assert.ThrowsAnyAsync<Exception>(() => Publisher.PublishAsync(_side.Store.All[0], CancellationToken.None));

        Assert.Empty(await OutboxAsync());
    }

    [Fact]
    public async Task The_trace_context_of_the_change_is_carried_to_the_outbox()
    {
        using var activity = new System.Diagnostics.Activity("request").SetIdFormat(System.Diagnostics.ActivityIdFormat.W3C).Start();
        await _side.SaveNewAsync(EventSourcedWriteSide.NewCustomer());
        activity.Stop();

        await PublishAllAsync();

        var message = Assert.Single(await OutboxAsync());
        Assert.NotNull(message.TraceParent);
        Assert.Contains(activity.TraceId.ToString(), message.TraceParent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_imported_customer_is_published_as_nothing()
    {
        var imported = new CustomerImportedDomainEvent(
            Guid.NewGuid(), "Ada", "Lovelace", new DateOnly(1990, 5, 17), Address.Empty, KYC.Domain.Enums.KYCStatus.Verified,
            null, false, null, EventSourcedWriteSide.Start, [], EventSourcedWriteSide.Start);
        await _side.Store.AppendAsync(CustomerStreams.Customer(imported.Id), ExpectedRevision.NoStream,
            [new CustomerEventSerializer().Serialize(imported, new EventMetadata())], CancellationToken.None);

        await PublishAllAsync();

        Assert.Empty(await OutboxAsync());
    }
}
