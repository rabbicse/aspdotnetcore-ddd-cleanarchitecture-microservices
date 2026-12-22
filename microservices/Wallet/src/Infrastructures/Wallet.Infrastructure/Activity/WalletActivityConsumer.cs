using System.Diagnostics;
using Mehedi.Application.SharedKernel.Enums;
using Mehedi.EventBus;
using Mehedi.EventBus.Diagnostics;
using Mehedi.Mediator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wallet.Application.IntegrationEvents.Consumed;
using Wallet.Application.UseCases.Activity;
using Wallet.Application.UseCases.Activity.Commands;

namespace Wallet.Infrastructure.Activity;

/// <summary>
/// The projection's thin consumer: Wallet.Worker's consumer group <c>wallet-activity</c> on <c>wallet.events</c> hands
/// each message here (it is that group's <see cref="IMessageDispatcher"/>), and it sends
/// <see cref="ProjectWalletActivityCommand"/>. It has its own dispatcher, not the service's, so it runs without the
/// inbox and never touches PostgreSQL: the rows are idempotent upserts keyed by the event, so a redelivered or replayed
/// event writes the same rows again and the inbox would only add a second database to every message.
/// </summary>
/// <remarks>
/// While the store is down (<c>Unavailable</c>) it waits and tries again, doubling up to
/// <see cref="WalletActivityConsumerOptions.MaxUnavailableBackoff"/>, for as long as it takes: the partition waits
/// (lag grows, <c>ConsumerGroupStalled</c> fires) and nothing is dead-lettered because ScyllaDB was down. Any other
/// failure throws, so the transport retries it and then dead-letters it to <c>wallet.dlq</c>.
/// </remarks>
public sealed partial class WalletActivityConsumer(
    IServiceScopeFactory scopes,
    EventTypeRegistry registry,
    IEventSerializer serializer,
    IOptions<WalletActivityOptions> options,
    WalletActivityMetrics metrics,
    TimeProvider time,
    ILogger<WalletActivityConsumer> logger) : IMessageDispatcher
{
    private readonly WalletActivityConsumerOptions _options = options.Value.Consumer;

    public async Task<DispatchOutcome> DispatchAsync(IncomingMessage message, string consumerName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var eventName = message.EventName;
        if (eventName is null || !registry.TryGetType(eventName, out var eventType)
                              || !WalletActivityProjection.ProjectedEvents.Contains(eventType))
        {
            return DispatchOutcome.UnknownEvent;
        }

        TraceContext.TryGetParent(message.Headers, out var parent);
        using var activity = EventBusDiagnostics.ActivitySource.StartActivity($"process {eventName}", ActivityKind.Consumer, parent);
        activity?.SetTag("messaging.operation.type", "process");
        activity?.SetTag("messaging.destination.name", message.Topic);
        activity?.SetTag("messaging.consumer.group.name", consumerName);

        var @event = serializer.Deserialize(message.Payload, eventType);
        var backoff = _options.UnavailableBackoff;
        while (true)
        {
            await using var scope = scopes.CreateAsyncScope();
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
            var result = await mediator.Send(new ProjectWalletActivityCommand(@event), cancellationToken).ConfigureAwait(false);
            if (result.Status == ResultStatus.Ok)
            {
                metrics.Projected(time.GetUtcNow().UtcDateTime - @event.OccurredOnUtc);
                return DispatchOutcome.Handled;
            }

            if (result.Status != ResultStatus.Unavailable)
            {
                activity?.SetStatus(ActivityStatusCode.Error, result.Status.ToString());
                throw new ConsumerFailedException(
                    $"{eventName} {@event.EventId}: {result.Status}. {string.Join(" ", result.Errors)}")
                {
                    Status = result.Status,
                };
            }

            LogStoreUnavailable(logger, eventName, @event.EventId, backoff, string.Join(" ", result.Errors));
            await Task.Delay(backoff, time, cancellationToken).ConfigureAwait(false);
            backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, _options.MaxUnavailableBackoff.Ticks));
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Activity of {EventName} {EventId} not written, the store is unavailable ({Reason}); trying again in {Backoff}")]
    private static partial void LogStoreUnavailable(ILogger logger, string eventName, Guid eventId, TimeSpan backoff, string reason);
}
