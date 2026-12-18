using FluentValidation;
using KYC.Application.Abstractions.Documents;
using KYC.Application.Abstractions.Idempotency;
using KYC.Application.Abstractions.Identity;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Enums;
using KYC.Domain.SeedWork;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Mediator;

namespace KYC.Application.UseCases.Customers.Documents;

/// <summary>Starts a document upload: records the document as pending and returns a presigned upload URL.</summary>
/// <param name="CustomerId">The customer the document belongs to.</param>
/// <param name="Kind"><c>IdentityDocument</c>, <c>Selfie</c> or <c>ProofOfAddress</c> (case-insensitive).</param>
/// <param name="ContentType"><c>image/jpeg</c>, <c>image/png</c> or <c>application/pdf</c>.</param>
/// <param name="Size">The file size in bytes; the stored file must have exactly this size.</param>
/// <param name="IdempotencyKey">
/// The <c>Idempotency-Key</c> header, or null. A retry with the same key and request gets the same document id (with
/// a freshly signed URL while the document is still pending) instead of a second pending document.
/// </param>
public sealed record RequestDocumentUploadCommand(
    Guid CustomerId, string Kind, string ContentType, long Size, string? IdempotencyKey = null)
    : IRequest<Result<IdempotentResponse<DocumentUploadResponse>>>
{
    /// <summary>The scope of an upload request's idempotency key.</summary>
    public const string Operation = "documents.request-upload";
}

/// <summary>What an upload request stores with its idempotency key: the document id only, never a signed URL.</summary>
public sealed record StoredDocumentUpload(Guid DocumentId);

/// <summary>Where and how to upload a requested document.</summary>
/// <param name="DocumentId">The new document's id; confirm the upload with it.</param>
/// <param name="UploadUrl">PUT the file here.</param>
/// <param name="Headers">Send these headers with the PUT (the content type is signed).</param>
/// <param name="ExpiresAt">The URL stops working at this time.</param>
public sealed record DocumentUploadResponse(
    Guid DocumentId, Uri UploadUrl, IReadOnlyDictionary<string, string> Headers, DateTimeOffset ExpiresAt);

public sealed class RequestDocumentUploadCommandValidator : AbstractValidator<RequestDocumentUploadCommand>
{
    public RequestDocumentUploadCommandValidator()
    {
        RuleFor(command => command.CustomerId).NotEmpty();
        RuleFor(command => command.Kind)
            .Must(kind => DocumentKinds.TryParse(kind, out _))
            .WithMessage($"Kind must be one of: {string.Join(", ", Enum.GetNames<DocumentKind>())}.");
        RuleFor(command => command.ContentType)
            .Must(type => type is not null && Customer.DocumentContentTypes.Contains(type.Trim().ToLowerInvariant()))
            .WithMessage($"ContentType must be one of: {string.Join(", ", Customer.DocumentContentTypes.Order(StringComparer.Ordinal))}.");
        RuleFor(command => command.Size).InclusiveBetween(1, Customer.MaxDocumentSize);
        RuleFor(command => command.IdempotencyKey)
            .Must(IdempotencyKeys.IsValid)
            .When(command => command.IdempotencyKey is not null)
            .OverridePropertyName("Idempotency-Key")
            .WithMessage($"The idempotency key must be 1 to {IdempotencyKeys.MaxLength} characters.");
    }
}

/// <remarks>
/// With an idempotency key (scoped by the caller) the document id is stored with the document (in its event's
/// metadata). A retry gets the same document back: 201 with a freshly signed upload URL while it is still pending
/// (the first URL may have expired), or 409 once it has been uploaded (a new URL would let the checked file be
/// overwritten). Ownership is checked before any replay.
/// </remarks>
public sealed class RequestDocumentUploadCommandHandler(
    ICustomerRepository repository,
    IUnitOfWork unitOfWork,
    IIdempotencyStore idempotency,
    IDocumentStorage storage,
    TimeProvider timeProvider,
    ICurrentCaller caller)
    : IRequestHandler<RequestDocumentUploadCommand, Result<IdempotentResponse<DocumentUploadResponse>>>
{
    public async Task<Result<IdempotentResponse<DocumentUploadResponse>>> Handle(
        RequestDocumentUploadCommand request, CancellationToken cancellationToken)
    {
        if (!storage.IsAvailable)
        {
            return Result<IdempotentResponse<DocumentUploadResponse>>.Unavailable(DocumentStorageMessages.Unavailable);
        }

        var customer = await repository.GetByIdAsync(request.CustomerId, cancellationToken);
        if (customer is null)
        {
            return Result<IdempotentResponse<DocumentUploadResponse>>.NotFound($"No customer found by Id: {request.CustomerId}");
        }

        if (!caller.CanAccess(customer.OwnerId))
        {
            return Result<IdempotentResponse<DocumentUploadResponse>>.Forbidden();
        }

        var key = IdempotencyKeys.For(
            RequestDocumentUploadCommand.Operation,
            caller.UserId,
            request.IdempotencyKey,
            new { request.CustomerId, request.Kind, request.ContentType, request.Size });
        var earlier = await IdempotencyKeys.FindAsync<StoredDocumentUpload>(
            idempotency, key, cancellationToken, recoverFrom: customer.Id);
        if (earlier is not null)
        {
            return Replay(customer, earlier);
        }

        CustomerDocument document;
        try
        {
            DocumentKinds.TryParse(request.Kind, out var kind);
            document = customer.RequestDocumentUpload(kind, request.ContentType, request.Size, timeProvider);
        }
        catch (DomainException rejected)
        {
            return Result<IdempotentResponse<DocumentUploadResponse>>.Conflict(rejected.Message);
        }

        IdempotencyKeys.Remember(
            idempotency, key, 201, new StoredDocumentUpload(document.Id), timeProvider.GetUtcNow().UtcDateTime);

        bool saved;
        try
        {
            saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (IdempotencyKeyInUseException)
        {
            return Result<IdempotentResponse<DocumentUploadResponse>>.Conflict(IdempotencyMessages.InUse);
        }
        catch (ConcurrencyConflictException conflict)
        {
            return Result<IdempotentResponse<DocumentUploadResponse>>.Conflict(conflict.Message);
        }

        if (!saved)
        {
            return Result<IdempotentResponse<DocumentUploadResponse>>.Error("The document could not be saved.");
        }

        // Signed only after the document is recorded: a URL never exists for a document the service does not know.
        return Result<IdempotentResponse<DocumentUploadResponse>>.Success(IdempotentResponse.Created(Sign(customer, document)));
    }

    private Result<IdempotentResponse<DocumentUploadResponse>> Replay(
        Customer customer, IdempotentResponse<StoredDocumentUpload> earlier)
    {
        if (earlier.Outcome == IdempotentOutcome.KeyReused)
        {
            return Result<IdempotentResponse<DocumentUploadResponse>>.Success(
                IdempotentResponse.KeyReused<DocumentUploadResponse>());
        }

        var document = customer.Documents.FirstOrDefault(d => d.Id == earlier.Body!.DocumentId);
        if (document is null || document.Status != DocumentStatus.Pending)
        {
            return Result<IdempotentResponse<DocumentUploadResponse>>.Conflict(
                "The document requested with this Idempotency-Key has already been uploaded; request a new upload with a new key.");
        }

        return Result<IdempotentResponse<DocumentUploadResponse>>.Success(IdempotentResponse.Replayed(Sign(customer, document)));
    }

    private DocumentUploadResponse Sign(Customer customer, CustomerDocument document)
    {
        var upload = storage.CreateUploadUrl(DocumentObjectKeys.For(customer.Id, document.Id), document.ContentType);
        return new DocumentUploadResponse(document.Id, upload.Url, upload.Headers, upload.ExpiresAt);
    }
}

/// <summary>Parses document kinds by name only (a number is not a kind).</summary>
internal static class DocumentKinds
{
    public static bool TryParse(string? value, out DocumentKind kind)
    {
        kind = default;
        return !string.IsNullOrWhiteSpace(value)
            && !char.IsAsciiDigit(value.Trim()[0])
            && !value.Trim().StartsWith('-')
            && Enum.TryParse(value.Trim(), ignoreCase: true, out kind)
            && Enum.IsDefined(kind);
    }
}
