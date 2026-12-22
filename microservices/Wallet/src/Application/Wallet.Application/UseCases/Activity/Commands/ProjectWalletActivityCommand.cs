using Mehedi.Application.SharedKernel.Responses;
using Mehedi.EventBus;
using Mehedi.Mediator;
using Wallet.Application.Abstractions.Activity;

namespace Wallet.Application.UseCases.Activity.Commands;

/// <summary>
/// Projects one of Wallet's integration events into the activity feed (Wallet.Worker, consumer group
/// <c>wallet-activity</c> on <c>wallet.events</c>). The answer is the number of rows written (0 for an event that is
/// not activity). <c>Unavailable</c> when the store cannot be reached: the consumer waits and tries again, it never
/// dead-letters an event because the feed's database is down.
/// </summary>
public sealed record ProjectWalletActivityCommand(IntegrationEvent Event) : IRequest<Result<int>>;

public sealed class ProjectWalletActivityCommandHandler(IWalletActivityStore store)
    : IRequestHandler<ProjectWalletActivityCommand, Result<int>>
{
    public async Task<Result<int>> Handle(ProjectWalletActivityCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!store.IsEnabled)
        {
            return Result<int>.Unavailable(WalletActivityMessages.TurnedOff);
        }

        var entries = WalletActivityProjection.EntriesFor(request.Event);
        if (entries.Count == 0)
        {
            return Result<int>.Success(0);
        }

        try
        {
            await store.AppendAsync(entries, cancellationToken).ConfigureAwait(false);
        }
        catch (WalletActivityStoreUnavailableException exception)
        {
            return Result<int>.Unavailable(exception.Message);
        }

        return Result<int>.Success(entries.Count);
    }
}
