using System.Diagnostics;
using KYC.Application.Abstractions;
using KYC.Write.Infrastructure.Persistence;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KYC.Write.Infrastructure.EventSourcing.Publishing;

/// <summary>
/// Publishes the customers' events (ADR 0006): a catch-up subscription to the event store's streams
/// <c>customer-*</c> that, for each event, maps it with <see cref="IIntegrationEventMapper"/> and, in one transaction of
/// the write database, stages the integration event in the outbox and advances its checkpoint. The outbox relay then
/// publishes to Kafka exactly as before: same topic, key, headers and payload; the <c>event-id</c> is the stored event's
/// id, so a redelivery is recognisable.
/// </summary>
/// <remarks>
/// Replicas share one lease on the checkpoint row: one subscribes, the others wait and take over when it expires.
/// Every checkpoint update is fenced by the lease owner, so a replica that lost its lease stages nothing.
/// </remarks>
public sealed partial class CustomerEventPublisher(
    IServiceScopeFactory scopes,
    IEventStreamStore store,
    CustomerEventSerializer serializer,
    IIntegrationEventMapper mapper,
    TimeProvider clock,
    IOptions<EventSourcingOptions> options,
    ILogger<CustomerEventPublisher> logger) : BackgroundService
{
    /// <summary>This replica's name on the lease (machine, process and a random id).</summary>
    public string LeaseOwner { get; } = LeaseOwnerName();

    private PublisherOptions Settings => options.Value.Publisher;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!await TryAcquireLeaseAsync(stoppingToken))
                {
                    await Task.Delay(Settings.RetryDelay, clock, stoppingToken);
                    continue;
                }

                await RunWhileLeasedAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                LogFailed(logger, exception, Settings.RetryDelay);
                try
                {
                    await Task.Delay(Settings.RetryDelay, clock, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        await ReleaseLeaseAsync();
    }

    private async Task RunWhileLeasedAsync(CancellationToken stoppingToken)
    {
        using var leased = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var renewal = RenewLeaseAsync(leased);
        try
        {
            var from = await ReadPositionAsync(leased.Token);
            LogSubscribing(logger, Settings.SubscriptionName, from?.CommitPosition);

            await foreach (var stored in store.SubscribeAsync(from, CustomerStreams.CustomerPrefix, leased.Token))
            {
                await PublishAsync(stored, leased.Token);
            }
        }
        catch (OperationCanceledException) when (leased.IsCancellationRequested && !stoppingToken.IsCancellationRequested)
        {
            LogLeaseLost(logger, Settings.SubscriptionName);
        }
        catch (LeaseLostException)
        {
            LogLeaseLost(logger, Settings.SubscriptionName);
        }
        finally
        {
            await leased.CancelAsync();
            await renewal;
        }
    }

    /// <summary>Stages one event's integration event (if any) and moves the checkpoint past it, in one transaction.</summary>
    public async Task PublishAsync(StoredEvent stored, CancellationToken cancellationToken)
    {
        var outgoing = serializer.Deserialize(stored) is { } domainEvent ? mapper.Map(domainEvent) : null;

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var now = clock.GetUtcNow().UtcDateTime;
        var leaseUntil = now + Settings.LeaseDuration;
        var commit = (long)stored.Position.CommitPosition;
        var prepare = (long)stored.Position.PreparePosition;
        var moved = await db.SubscriptionCheckpoints
            .Where(c => c.Name == Settings.SubscriptionName && c.LeaseOwner == LeaseOwner)
            .ExecuteUpdateAsync(set => set
                .SetProperty(c => c.CommitPosition, commit)
                .SetProperty(c => c.PreparePosition, prepare)
                .SetProperty(c => c.LeaseUntil, leaseUntil)
                .SetProperty(c => c.UpdatedOn, now), cancellationToken);
        if (moved == 0)
        {
            // Another replica took the lease: it publishes from the checkpoint; this one stages nothing.
            throw new LeaseLostException();
        }

        if (outgoing is not null
            && !await db.Set<OutboxMessage>().AnyAsync(m => m.Id == outgoing.Event.EventId, cancellationToken))
        {
            // The trace of the change continues through the outbox (it captures the current activity).
            using var activity = StartActivity(stored);
            scope.ServiceProvider.GetRequiredService<IOutbox>().Add(outgoing.Topic, outgoing.Key, outgoing.Event);
            await db.SaveChangesAsync(cancellationToken);
            LogStaged(logger, outgoing.Event.EventId, stored.EventType, stored.Stream);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Makes sure the checkpoint row exists: a new one starts at the current end of the store (see ADR 0006).</summary>
    public static async Task EnsureCheckpointAsync(
        ApplicationDbContext db, IEventStreamStore store, string name, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (await db.SubscriptionCheckpoints.AsNoTracking().AnyAsync(c => c.Name == name, cancellationToken))
        {
            return;
        }

        var end = await store.ReadEndPositionAsync(cancellationToken);
        var checkpoint = new SubscriptionCheckpoint
        {
            Name = name,
            CommitPosition = end is { } e ? (long)e.CommitPosition : null,
            PreparePosition = end is { } p ? (long)p.PreparePosition : null,
            UpdatedOn = clock.GetUtcNow().UtcDateTime,
        };
        db.SubscriptionCheckpoints.Add(checkpoint);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Another process created it at the same moment? Then there is nothing to do.
            db.Entry(checkpoint).State = EntityState.Detached;
            if (!await db.SubscriptionCheckpoints.AsNoTracking().AnyAsync(c => c.Name == name, CancellationToken.None))
            {
                throw;
            }
        }
        finally
        {
            db.Entry(checkpoint).State = EntityState.Detached;
        }
    }

    private async Task<bool> TryAcquireLeaseAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await EnsureCheckpointAsync(db, store, Settings.SubscriptionName, clock, cancellationToken);

        var now = clock.GetUtcNow().UtcDateTime;
        var until = now + Settings.LeaseDuration;
        return await db.SubscriptionCheckpoints
            .Where(c => c.Name == Settings.SubscriptionName
                        && (c.LeaseOwner == null || c.LeaseOwner == LeaseOwner || c.LeaseUntil == null || c.LeaseUntil < now))
            .ExecuteUpdateAsync(set => set
                .SetProperty(c => c.LeaseOwner, LeaseOwner)
                .SetProperty(c => c.LeaseUntil, until)
                .SetProperty(c => c.UpdatedOn, now), cancellationToken) == 1;
    }

    private async Task RenewLeaseAsync(CancellationTokenSource leased)
    {
        try
        {
            while (!leased.IsCancellationRequested)
            {
                await Task.Delay(Settings.LeaseDuration / 3, clock, leased.Token);

                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var now = clock.GetUtcNow().UtcDateTime;
                var until = now + Settings.LeaseDuration;
                var renewed = await db.SubscriptionCheckpoints
                    .Where(c => c.Name == Settings.SubscriptionName && c.LeaseOwner == LeaseOwner)
                    .ExecuteUpdateAsync(set => set.SetProperty(c => c.LeaseUntil, until), leased.Token);
                if (renewed == 0)
                {
                    await leased.CancelAsync();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped, or the subscription ended.
        }
        catch (Exception exception)
        {
            // Cannot tell whether the lease still holds: stop, and compete for it again.
            LogFailed(logger, exception, Settings.RetryDelay);
            await leased.CancelAsync();
        }
    }

    private async Task<GlobalPosition?> ReadPositionAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var checkpoint = await db.SubscriptionCheckpoints.AsNoTracking()
            .SingleAsync(c => c.Name == Settings.SubscriptionName, cancellationToken);
        return checkpoint.Position;
    }

    private async Task ReleaseLeaseAsync()
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.SubscriptionCheckpoints
                .Where(c => c.Name == Settings.SubscriptionName && c.LeaseOwner == LeaseOwner)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(c => c.LeaseOwner, (string?)null)
                    .SetProperty(c => c.LeaseUntil, (DateTime?)null), CancellationToken.None);
        }
        catch (Exception exception)
        {
            // It expires on its own.
            LogFailed(logger, exception, TimeSpan.Zero);
        }
    }

    private static string LeaseOwnerName()
    {
        // The id at the end keeps it unique when the machine name has to be cut.
        var name = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";
        return name.Length <= SubscriptionCheckpointConfiguration.NameMaxLength
            ? name
            : name[^SubscriptionCheckpointConfiguration.NameMaxLength..];
    }

    private sealed class LeaseLostException() : Exception("The publishing lease was lost.");

    private static Activity? StartActivity(StoredEvent stored)
    {
        var metadata = EventMetadata.From(stored.Metadata);
        if (metadata.TraceParent is null)
        {
            return null;
        }

        var activity = new Activity("kyc.customer-events publish");
        activity.SetParentId(metadata.TraceParent);
        activity.TraceStateString = metadata.TraceState;
        return activity.Start();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Subscription {Subscription} starts after commit position {CommitPosition}")]
    private static partial void LogSubscribing(ILogger logger, string subscription, ulong? commitPosition);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Staged integration event {EventId} for {EventType} of {Stream}")]
    private static partial void LogStaged(ILogger logger, Guid eventId, string eventType, string stream);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Subscription {Subscription}: the publishing lease was lost; competing for it again")]
    private static partial void LogLeaseLost(ILogger logger, string subscription);

    [LoggerMessage(Level = LogLevel.Error, Message = "Publishing customer events failed; trying again in {Delay}")]
    private static partial void LogFailed(ILogger logger, Exception exception, TimeSpan delay);
}
