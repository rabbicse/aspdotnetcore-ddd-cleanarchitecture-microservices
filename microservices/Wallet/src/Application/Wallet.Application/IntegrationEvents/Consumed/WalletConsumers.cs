using Mehedi.Application.SharedKernel.Enums;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.EventBus;
using Mehedi.Mediator;
using Wallet.Application.UseCases.TopUps.Commands;
using Wallet.Application.UseCases.Transfers.Commands;
using Wallet.Application.UseCases.Wallets.Commands;
using Wallet.Application.UseCases.Withdrawals.Commands;
using Wallet.Domain.Wallets;

namespace Wallet.Application.IntegrationEvents.Consumed;

// Wallet.Worker's consumers. Each runs behind the idempotent inbox (same transaction as its change), so a redelivered
// event is skipped, and each command is itself idempotent (the aggregates absorb a late or repeated result).
// A command that does not succeed throws: the transport retries with backoff, then dead-letters the message to
// wallet.dlq. A concurrency conflict succeeds on a retry; an unknown transfer or withdrawal ends in the dead-letter
// topic for someone to look at.

/// <summary>Case 1: <c>kyc.customer-verified.v1</c> opens the customer's wallet, or reactivates a suspended one.</summary>
public sealed class CustomerVerifiedConsumer(IMediator mediator) : IIntegrationEventHandler<CustomerVerifiedIntegrationEvent>
{
    public async Task HandleAsync(
        CustomerVerifiedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        var result = await mediator.Send(new OpenWalletCommand(@event.CustomerId, @event.OccurredOnUtc, @event.OwnerId), cancellationToken)
            .ConfigureAwait(false);
        ConsumerResult.EnsureSucceeded(result, context);
    }
}

/// <summary>
/// The rest of the customer's KYC lifecycle: updated (Pending again) and rejected suspend the wallet, deleted closes it.
/// A customer without a wallet (never verified) is left as is.
/// </summary>
public sealed class CustomerLifecycleConsumer(IMediator mediator) :
    IIntegrationEventHandler<CustomerUpdatedIntegrationEvent>,
    IIntegrationEventHandler<CustomerRejectedIntegrationEvent>,
    IIntegrationEventHandler<CustomerDeletedIntegrationEvent>
{
    public async Task HandleAsync(
        CustomerUpdatedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        var result = await mediator.Send(
            new SuspendWalletCommand(@event.CustomerId, WalletAccount.KycPendingReason, @event.OccurredOnUtc), cancellationToken)
            .ConfigureAwait(false);
        ConsumerResult.EnsureSucceeded(result, context);
    }

    public async Task HandleAsync(
        CustomerRejectedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        var result = await mediator.Send(
            new SuspendWalletCommand(@event.CustomerId, WalletAccount.KycRejectedReason, @event.OccurredOnUtc), cancellationToken)
            .ConfigureAwait(false);
        ConsumerResult.EnsureSucceeded(result, context);
    }

    public async Task HandleAsync(
        CustomerDeletedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        var result = await mediator.Send(new CloseWalletCommand(@event.CustomerId, @event.OccurredOnUtc), cancellationToken).ConfigureAwait(false);
        ConsumerResult.EnsureSucceeded(result, context);
    }
}

/// <summary>Case 3: the card gateway's answer about a top-up credits the wallet or declines the top-up.</summary>
public sealed class CardChargeResultConsumer(IMediator mediator) :
    IIntegrationEventHandler<CardChargeApprovedIntegrationEvent>,
    IIntegrationEventHandler<CardChargeDeclinedIntegrationEvent>
{
    public async Task HandleAsync(
        CardChargeApprovedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        var result = await mediator.Send(
            new CompleteTopUpCommand(@event.TopUpId, @event.Amount, @event.Currency, @event.CardReference), cancellationToken)
            .ConfigureAwait(false);
        ConsumerResult.EnsureSucceeded(result, context);
    }

    public async Task HandleAsync(
        CardChargeDeclinedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        var result = await mediator.Send(new DeclineTopUpCommand(@event.TopUpId, @event.ReasonCode), cancellationToken)
            .ConfigureAwait(false);
        ConsumerResult.EnsureSucceeded(result, context);
    }
}

/// <summary>Cases 4 and 5: Screening's answer about a transfer completes it or rejects it (compensation).</summary>
public sealed class TransferScreeningResultConsumer(IMediator mediator) :
    IIntegrationEventHandler<TransferClearedIntegrationEvent>,
    IIntegrationEventHandler<TransferFlaggedIntegrationEvent>
{
    public async Task HandleAsync(
        TransferClearedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        var result = await mediator.Send(new CompleteTransferCommand(@event.TransferId), cancellationToken).ConfigureAwait(false);
        ConsumerResult.EnsureSucceeded(result, context);
    }

    public async Task HandleAsync(
        TransferFlaggedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        var result = await mediator.Send(new RejectTransferCommand(@event.TransferId, @event.ReasonCode), cancellationToken)
            .ConfigureAwait(false);
        ConsumerResult.EnsureSucceeded(result, context);
    }
}

/// <summary>
/// Cases 4 and 5 across shards: the two legs of a transfer that settles through the clearing accounts. The credit
/// request is handled on the recipient's shard, its answers on the sender's (the message key routes each).
/// </summary>
public sealed class TransferLegConsumer(IMediator mediator) :
    IIntegrationEventHandler<TransferCreditRequestedIntegrationEvent>,
    IIntegrationEventHandler<TransferCreditedIntegrationEvent>,
    IIntegrationEventHandler<TransferCreditRefusedIntegrationEvent>
{
    public async Task HandleAsync(
        TransferCreditRequestedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        var result = await mediator.Send(
            new CreditTransferCommand(
                @event.TransferId, @event.SenderWalletId, @event.SenderCustomerId, @event.RecipientWalletId,
                @event.RecipientCustomerId, @event.Amount, @event.Currency),
            cancellationToken).ConfigureAwait(false);
        ConsumerResult.EnsureSucceeded(result, context);
    }

    public async Task HandleAsync(
        TransferCreditedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        var result = await mediator.Send(new ConfirmTransferCreditCommand(@event.TransferId, @event.SenderCustomerId), cancellationToken)
            .ConfigureAwait(false);
        ConsumerResult.EnsureSucceeded(result, context);
    }

    public async Task HandleAsync(
        TransferCreditRefusedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        var result = await mediator.Send(
            new RefuseTransferCreditCommand(@event.TransferId, @event.SenderCustomerId, @event.ReasonCode), cancellationToken)
            .ConfigureAwait(false);
        ConsumerResult.EnsureSucceeded(result, context);
    }
}

/// <summary>Case 6: Payout's answer about a withdrawal captures the hold or releases it (compensation).</summary>
public sealed class PayoutResultConsumer(IMediator mediator) :
    IIntegrationEventHandler<PayoutSucceededIntegrationEvent>,
    IIntegrationEventHandler<PayoutFailedIntegrationEvent>
{
    public async Task HandleAsync(
        PayoutSucceededIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        var result = await mediator.Send(new CompleteWithdrawalCommand(@event.WithdrawalId), cancellationToken).ConfigureAwait(false);
        ConsumerResult.EnsureSucceeded(result, context);
    }

    public async Task HandleAsync(
        PayoutFailedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        var result = await mediator.Send(new FailWithdrawalCommand(@event.WithdrawalId, @event.ReasonCode), cancellationToken)
            .ConfigureAwait(false);
        ConsumerResult.EnsureSucceeded(result, context);
    }
}

/// <summary>Thrown when a consumed event's use case did not succeed, so the transport retries it (then dead-letters it).</summary>
public sealed class ConsumerFailedException : Exception
{
    public ConsumerFailedException() { }

    public ConsumerFailedException(string message) : base(message) { }

    public ConsumerFailedException(string message, Exception innerException) : base(message, innerException) { }

    /// <summary>The result status of the use case (for example <c>Conflict</c>, retried; <c>NotFound</c>, dead-lettered).</summary>
    public ResultStatus Status { get; init; }
}

internal static class ConsumerResult
{
    public static void EnsureSucceeded<T>(Result<T> result, ConsumeContext context)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(context);
        if (result.Status == ResultStatus.Ok)
        {
            return;
        }

        // Errors carry ids and rule messages only, never personal data.
        throw new ConsumerFailedException(
            $"{context.EventName} {context.EventId}: {result.Status}. {string.Join(" ", result.Errors)}")
        {
            Status = result.Status,
        };
    }
}
