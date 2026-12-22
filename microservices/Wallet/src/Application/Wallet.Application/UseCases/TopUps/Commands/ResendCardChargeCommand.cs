using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wallet.Application.Abstractions;
using Wallet.Application.Sagas;
using Wallet.Application.Sharding;
using Wallet.Domain.TopUps;

namespace Wallet.Application.UseCases.TopUps.Commands;

/// <summary>
/// Case 3, re-ask: the card gateway has not answered a pending top-up within <see cref="SagaOptions.TopUpResendAfter"/>
/// (its <c>wallet.card-charge-requested.v1</c> or the answer may have been lost). One transaction records the repeat on
/// the top-up and adds <c>wallet.card-charge-requested.v1</c> again to the outbox (a new event id, the same top-up id
/// and amount): Partners is idempotent on the top-up id, so it charges at most once and re-sends the answer it kept.
/// The top-up decides (<see cref="TopUp.RequestChargeAgain"/>): one that finished meanwhile, was asked for too
/// recently, or was asked for <see cref="SagaOptions.TopUpMaxResends"/> times already, is left as is. Never fails the
/// top-up. Returns what the top-up did.
/// </summary>
public sealed record ResendCardChargeCommand(Guid TopUpId) : IRequest<Result<ChargeResendOutcome>>, IShardRouted
{
    /// <summary>Routes the request to its shard (<see cref="ShardRoutingBehavior{TRequest,TResponse}"/>).</summary>
    public ShardKey ShardKey => ShardKey.ForId(TopUpId);
}

public sealed class ResendCardChargeCommandValidator : AbstractValidator<ResendCardChargeCommand>
{
    public ResendCardChargeCommandValidator() => RuleFor(command => command.TopUpId).NotEmpty();
}

public sealed partial class ResendCardChargeCommandHandler(
    ITopUpRepository topUps,
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    IOptions<SagaOptions> options,
    ILogger<ResendCardChargeCommandHandler> logger) : IRequestHandler<ResendCardChargeCommand, Result<ChargeResendOutcome>>
{
    public async Task<Result<ChargeResendOutcome>> Handle(ResendCardChargeCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var topUp = await topUps.GetAsync(request.TopUpId, cancellationToken).ConfigureAwait(false);
        if (topUp is null)
        {
            return Result<ChargeResendOutcome>.NotFound($"No top-up found by Id: {request.TopUpId}");
        }

        var settings = options.Value;
        var outcome = topUp.RequestChargeAgain(settings.TopUpResendAfter, settings.TopUpMaxResends, clock);
        if (outcome == ChargeResendOutcome.LimitReached)
        {
            LogLimitReached(logger, topUp.Id, topUp.ChargeResends);
        }

        if (outcome != ChargeResendOutcome.Sent)
        {
            return Result<ChargeResendOutcome>.Success(outcome);
        }

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ConcurrencyConflictException)
        {
            // The gateway's answer (or another worker replica) changed the top-up first; the next sweep looks again.
            return Result<ChargeResendOutcome>.Conflict("The top-up was changed by another request. Retry.");
        }

        LogResent(logger, topUp.Id, topUp.ChargeResends, settings.TopUpMaxResends);
        return Result<ChargeResendOutcome>.Success(outcome);
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Top-up {TopUpId}: the card gateway has not answered; charge asked for again ({Resends} of {MaxResends})")]
    private static partial void LogResent(ILogger logger, Guid topUpId, int resends, int maxResends);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Top-up {TopUpId}: still no answer from the card gateway after {Resends} repeats; it stays pending (alerted)")]
    private static partial void LogLimitReached(ILogger logger, Guid topUpId, int resends);
}
