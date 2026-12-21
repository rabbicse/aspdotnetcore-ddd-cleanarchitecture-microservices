using FluentValidation;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Partners.Application.Randomness;
using Partners.Domain.BankPayments;
using Partners.Domain.SeedWork;

namespace Partners.Application.UseCases.BankPayments;

/// <summary>
/// The fake bank handles one attempt of a payout (<c>payout.bank-payment-requested.v1</c>): the call is counted; a key
/// with a definitive answer gets it again (re-sent under the same event id); otherwise <see cref="FakeBankRules"/>
/// decides: accept or decline (kept and sent), unavailable (sent, not kept) or lose the answer (accepted and kept, but
/// nothing sent). One unit of work: the payment row and the answer in the outbox commit together (inside the inbox
/// transaction). The beneficiary reference is looked at for its demo prefix only: never stored, never logged.
/// </summary>
public sealed record PayToBankCommand(Guid PayoutId, int Attempt, long Amount, string Currency, string BeneficiaryRef)
    : IRequest<BankPaymentResult>;

/// <param name="Result">What the call came to: decided now, the stored answer repeated, or a reused key refused.</param>
/// <param name="Behaviour">What the bank did with a call it had no answer for; <see langword="null"/> if it re-sent its
/// earlier answer or refused a reused key.</param>
/// <param name="Calls">Calls with this key so far.</param>
public sealed record BankPaymentResult(BankCallResult Result, BankBehaviour? Behaviour, int Calls);

public sealed class PayToBankCommandValidator : AbstractValidator<PayToBankCommand>
{
    /// <summary>The longest beneficiary reference accepted (Payout's limit).</summary>
    public const int MaxBeneficiaryRefLength = 128;

    public PayToBankCommandValidator()
    {
        RuleFor(command => command.PayoutId).NotEmpty();
        RuleFor(command => command.Attempt).GreaterThan(0);
        RuleFor(command => command.Amount).GreaterThan(0);
        RuleFor(command => command.Currency).Must(Money.IsCurrencyCode)
            .WithMessage("The currency must be an ISO 4217 code (three upper-case letters).");
        RuleFor(command => command.BeneficiaryRef).NotEmpty().MaximumLength(MaxBeneficiaryRefLength);
    }
}

public sealed partial class PayToBankCommandHandler(
    IBankPaymentRepository payments,
    IUnitOfWork unitOfWork,
    BankRandomSource random,
    IOptions<FakeBankOptions> options,
    TimeProvider timeProvider,
    ILogger<PayToBankCommandHandler> logger) : IRequestHandler<PayToBankCommand, BankPaymentResult>
{
    public async Task<BankPaymentResult> Handle(PayToBankCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var settings = options.Value;
        var now = timeProvider.GetUtcNow().UtcDateTime;

        var amount = Money.Create(request.Amount, request.Currency);

        var payment = await payments.GetAsync(request.PayoutId, cancellationToken).ConfigureAwait(false);
        if (payment is null)
        {
            payment = BankPayment.Open(request.PayoutId, amount, now);
            payments.Add(payment);
        }

        var call = payment.Call(
            request.Attempt,
            amount,
            calls => FakeBankRules.Decide(
                request.BeneficiaryRef, calls, settings.FailureRate, settings.DeclineShare, random.NextSample(), random.NextSample()),
            now);

        // A lost race with another request for the same key is a ConcurrencyConflictException: the consumer retries.
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        switch (call.Result)
        {
            case BankCallResult.Decided:
                LogAnswered(logger, payment.IdempotencyKey, request.Attempt, payment.Calls, call.Behaviour.GetValueOrDefault());
                break;
            case BankCallResult.Repeated:
                LogRepeated(logger, payment.IdempotencyKey, request.Attempt, payment.Calls, payment.Outcome.GetValueOrDefault());
                break;
            default:
                LogKeyReused(logger, payment.IdempotencyKey, request.Attempt);
                break;
        }

        return new BankPaymentResult(call.Result, call.Behaviour, payment.Calls);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Fake bank: payout {PayoutId} attempt {Attempt} (call {Calls}): {Behaviour}")]
    private static partial void LogAnswered(ILogger logger, Guid payoutId, int attempt, int calls, BankBehaviour behaviour);

    [LoggerMessage(Level = LogLevel.Information, Message = "Fake bank: payout {PayoutId} attempt {Attempt} (call {Calls}) repeats an answered key; same answer re-sent ({Outcome}), nothing paid twice")]
    private static partial void LogRepeated(ILogger logger, Guid payoutId, int attempt, int calls, BankPaymentOutcome outcome);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Fake bank: payout {PayoutId} attempt {Attempt} sent again with another amount or currency; refused")]
    private static partial void LogKeyReused(ILogger logger, Guid payoutId, int attempt);
}
