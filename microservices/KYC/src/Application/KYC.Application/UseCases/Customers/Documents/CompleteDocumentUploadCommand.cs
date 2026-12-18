using FluentValidation;
using KYC.Application.Abstractions.Documents;
using KYC.Application.Abstractions.Idempotency;
using KYC.Application.Abstractions.Identity;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.SeedWork;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;

namespace KYC.Application.UseCases.Customers.Documents;

/// <summary>
/// Confirms that a requested document was uploaded: checks the stored file against what was declared and marks the
/// document uploaded, which publishes <c>kyc.customer-document-uploaded.v1</c>.
/// </summary>
/// <remarks>
/// Already idempotent by state: completing an uploaded document changes nothing and raises no event (204). With an
/// <c>Idempotency-Key</c> a retry also gets <c>Idempotency-Replayed: true</c>, and the same key for another document is
/// refused (422).
/// </remarks>
public sealed record CompleteDocumentUploadCommand(Guid CustomerId, Guid DocumentId, string? IdempotencyKey = null)
    : IRequest<Result<IdempotentResponse<Unit>>>
{
    /// <summary>The scope of a completion's idempotency key.</summary>
    public const string Operation = "documents.complete-upload";
}

public sealed class CompleteDocumentUploadCommandValidator : AbstractValidator<CompleteDocumentUploadCommand>
{
    public CompleteDocumentUploadCommandValidator()
    {
        RuleFor(command => command.CustomerId).NotEmpty();
        RuleFor(command => command.DocumentId).NotEmpty();
        RuleFor(command => command.IdempotencyKey)
            .Must(IdempotencyKeys.IsValid)
            .When(command => command.IdempotencyKey is not null)
            .OverridePropertyName("Idempotency-Key")
            .WithMessage($"The idempotency key must be 1 to {IdempotencyKeys.MaxLength} characters.");
    }
}

public sealed partial class CompleteDocumentUploadCommandHandler(
    ICustomerRepository repository,
    IUnitOfWork unitOfWork,
    IIdempotencyStore idempotency,
    IDocumentStorage storage,
    TimeProvider timeProvider,
    ILogger<CompleteDocumentUploadCommandHandler> logger,
    ICurrentCaller caller)
    : IRequestHandler<CompleteDocumentUploadCommand, Result<IdempotentResponse<Unit>>>
{
    public async Task<Result<IdempotentResponse<Unit>>> Handle(CompleteDocumentUploadCommand request, CancellationToken cancellationToken)
    {
        if (!storage.IsAvailable)
        {
            return Result<IdempotentResponse<Unit>>.Unavailable(DocumentStorageMessages.Unavailable);
        }

        var customer = await repository.GetByIdAsync(request.CustomerId, cancellationToken);

        // Ownership first: someone else's customer does not tell which documents it has.
        if (customer is not null && !caller.CanAccess(customer.OwnerId))
        {
            return Result<IdempotentResponse<Unit>>.Forbidden();
        }

        var document = customer?.Documents.FirstOrDefault(d => d.Id == request.DocumentId);
        if (customer is null || document is null)
        {
            return Result<IdempotentResponse<Unit>>.NotFound($"No document {request.DocumentId} found for customer {request.CustomerId}");
        }

        var idempotencyKey = IdempotencyKeys.For(
            CompleteDocumentUploadCommand.Operation, caller.UserId, request.IdempotencyKey,
            new { request.CustomerId, request.DocumentId });
        var earlier = await IdempotencyKeys.FindAsync<Unit>(
            idempotency, idempotencyKey, cancellationToken, recoverFrom: customer.Id);
        if (earlier is not null)
        {
            return Result<IdempotentResponse<Unit>>.Success(earlier);
        }

        var key = DocumentObjectKeys.For(customer.Id, document.Id);
        var stored = await storage.GetMetadataAsync(key, cancellationToken);
        if (stored is null)
        {
            return Result<IdempotentResponse<Unit>>.Conflict("Nothing has been uploaded for this document yet.");
        }

        try
        {
            customer.CompleteDocumentUpload(document.Id, stored.Size, stored.ContentType, timeProvider);
        }
        catch (DomainException rejected)
        {
            // Not what was declared: do not keep an unchecked file. The document stays pending; the client can
            // request a new upload.
            LogMismatch(logger, customer.Id, document.Id);
            await storage.DeleteAsync(key, cancellationToken);
            return Result<IdempotentResponse<Unit>>.Conflict(rejected.Message);
        }

        IdempotencyKeys.Remember<object>(idempotency, idempotencyKey, 204, null, timeProvider.GetUtcNow().UtcDateTime);

        bool saved;
        try
        {
            saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (IdempotencyKeyInUseException)
        {
            return Result<IdempotentResponse<Unit>>.Conflict(IdempotencyMessages.InUse);
        }
        catch (ConcurrencyConflictException conflict)
        {
            return Result<IdempotentResponse<Unit>>.Conflict(conflict.Message);
        }

        return saved
            ? Result<IdempotentResponse<Unit>>.Success(IdempotentResponse.Created(Unit.Value))
            : Result<IdempotentResponse<Unit>>.Error("The document could not be saved.");
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Deleted the upload of document {DocumentId} for customer {CustomerId}: it does not match the declared type or size")]
    private static partial void LogMismatch(ILogger logger, Guid customerId, Guid documentId);
}
