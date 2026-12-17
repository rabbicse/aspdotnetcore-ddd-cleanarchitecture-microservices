using FluentValidation;
using KYC.Application.Abstractions.Documents;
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
public sealed record CompleteDocumentUploadCommand(Guid CustomerId, Guid DocumentId) : IRequest<Result<Unit>>;

public sealed class CompleteDocumentUploadCommandValidator : AbstractValidator<CompleteDocumentUploadCommand>
{
    public CompleteDocumentUploadCommandValidator()
    {
        RuleFor(command => command.CustomerId).NotEmpty();
        RuleFor(command => command.DocumentId).NotEmpty();
    }
}

public sealed partial class CompleteDocumentUploadCommandHandler(
    ICustomerRepository repository,
    IUnitOfWork unitOfWork,
    IDocumentStorage storage,
    TimeProvider timeProvider,
    ILogger<CompleteDocumentUploadCommandHandler> logger,
    ICurrentCaller caller)
    : IRequestHandler<CompleteDocumentUploadCommand, Result<Unit>>
{
    public async Task<Result<Unit>> Handle(CompleteDocumentUploadCommand request, CancellationToken cancellationToken)
    {
        if (!storage.IsAvailable)
        {
            return Result<Unit>.Unavailable(DocumentStorageMessages.Unavailable);
        }

        var customer = await repository.GetByIdAsync(request.CustomerId, cancellationToken);

        // Ownership first: someone else's customer does not tell which documents it has.
        if (customer is not null && !caller.CanAccess(customer.OwnerId))
        {
            return Result<Unit>.Forbidden();
        }

        var document = customer?.Documents.FirstOrDefault(d => d.Id == request.DocumentId);
        if (customer is null || document is null)
        {
            return Result<Unit>.NotFound($"No document {request.DocumentId} found for customer {request.CustomerId}");
        }

        var key = DocumentObjectKeys.For(customer.Id, document.Id);
        var stored = await storage.GetMetadataAsync(key, cancellationToken);
        if (stored is null)
        {
            return Result<Unit>.Conflict("Nothing has been uploaded for this document yet.");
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
            return Result<Unit>.Conflict(rejected.Message);
        }

        return await unitOfWork.SaveChangesAsync(cancellationToken)
            ? Result<Unit>.Success(Unit.Value)
            : Result<Unit>.Error("The document could not be saved.");
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Deleted the upload of document {DocumentId} for customer {CustomerId}: it does not match the declared type or size")]
    private static partial void LogMismatch(ILogger logger, Guid customerId, Guid documentId);
}
