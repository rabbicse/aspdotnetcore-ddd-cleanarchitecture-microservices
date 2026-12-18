using FluentValidation;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Partners.Application.Randomness;
using Partners.Domain.CardCharges;

namespace Partners.Application.UseCases.CardCharges;

/// <summary>
/// The fake card gateway handles <c>wallet.card-charge-requested.v1</c>: the first request for a top-up id charges the
/// card (approved, or declined at <see cref="CardGatewayOptions.DeclineRate"/>) and keeps the answer; a repeated one
/// re-sends the kept answer under the same event id (another amount or currency: <c>idempotency-key-mismatch</c>, not
/// kept). One unit of work: the charge row and the answer in the outbox commit together (inside the inbox transaction).
/// </summary>
public sealed record ChargeCardCommand(Guid TopUpId, Guid WalletId, long Amount, string Currency) : IRequest<CardChargeResult>;

/// <param name="Outcome">The answer sent.</param>
/// <param name="ReasonCode">Why it was declined, when declined.</param>
/// <param name="Repeated"><see langword="true"/> if the top-up id was known (the answer was re-sent, or refused as a mismatch).</param>
public sealed record CardChargeResult(CardChargeOutcome Outcome, string? ReasonCode, bool Repeated);

public sealed class ChargeCardCommandValidator : AbstractValidator<ChargeCardCommand>
{
    public ChargeCardCommandValidator()
    {
        RuleFor(command => command.TopUpId).NotEmpty();
        RuleFor(command => command.WalletId).NotEmpty();
        RuleFor(command => command.Amount).GreaterThan(0);
        RuleFor(command => command.Currency).NotEmpty().Length(3);
    }
}

public sealed partial class ChargeCardCommandHandler(
    ICardChargeRepository charges,
    IUnitOfWork unitOfWork,
    CardRandomSource random,
    IOptions<CardGatewayOptions> options,
    TimeProvider timeProvider,
    ILogger<ChargeCardCommandHandler> logger) : IRequestHandler<ChargeCardCommand, CardChargeResult>
{
    public async Task<CardChargeResult> Handle(ChargeCardCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = timeProvider.GetUtcNow().UtcDateTime;

        CardChargeResult result;
        var charge = await charges.GetAsync(request.TopUpId, cancellationToken).ConfigureAwait(false);
        if (charge is null)
        {
            var decline = random.NextSample() < options.Value.DeclineRate;
            charge = CardCharge.Charge(request.TopUpId, request.WalletId, request.Amount, request.Currency, decline, now);
            charges.Add(charge);
            result = new CardChargeResult(charge.Outcome, charge.ReasonCode, Repeated: false);
            LogCharged(logger, charge.TopUpId, charge.Outcome);
        }
        else if (charge.Repeat(request.Amount, request.Currency, now))
        {
            result = new CardChargeResult(charge.Outcome, charge.ReasonCode, Repeated: true);
            LogRepeated(logger, charge.TopUpId, charge.Requests, charge.Outcome);
        }
        else
        {
            result = new CardChargeResult(CardChargeOutcome.Declined, CardDeclineReasons.IdempotencyKeyMismatch, Repeated: true);
            LogMismatch(logger, charge.TopUpId);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Fake card gateway: top-up {TopUpId} {Outcome}")]
    private static partial void LogCharged(ILogger logger, Guid topUpId, CardChargeOutcome outcome);

    [LoggerMessage(Level = LogLevel.Information, Message = "Fake card gateway: top-up {TopUpId} requested again (request {Requests}); same answer re-sent ({Outcome}), nothing charged twice")]
    private static partial void LogRepeated(ILogger logger, Guid topUpId, int requests, CardChargeOutcome outcome);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Fake card gateway: top-up {TopUpId} sent again with another amount or currency; refused")]
    private static partial void LogMismatch(ILogger logger, Guid topUpId);
}
