using FluentValidation;
using KYC.Application.Abstractions.Documents;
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
public sealed record RequestDocumentUploadCommand(Guid CustomerId, string Kind, string ContentType, long Size)
    : IRequest<Result<DocumentUploadResponse>>;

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
    }
}

public sealed class RequestDocumentUploadCommandHandler(
    ICustomerRepository repository,
    IUnitOfWork unitOfWork,
    IDocumentStorage storage,
    TimeProvider timeProvider,
    ICurrentCaller caller)
    : IRequestHandler<RequestDocumentUploadCommand, Result<DocumentUploadResponse>>
{
    public async Task<Result<DocumentUploadResponse>> Handle(
        RequestDocumentUploadCommand request, CancellationToken cancellationToken)
    {
        if (!storage.IsAvailable)
        {
            return Result<DocumentUploadResponse>.Unavailable(DocumentStorageMessages.Unavailable);
        }

        var customer = await repository.GetByIdAsync(request.CustomerId, cancellationToken);
        if (customer is null)
        {
            return Result<DocumentUploadResponse>.NotFound($"No customer found by Id: {request.CustomerId}");
        }

        if (!caller.CanAccess(customer.OwnerId))
        {
            return Result<DocumentUploadResponse>.Forbidden();
        }

        CustomerDocument document;
        try
        {
            DocumentKinds.TryParse(request.Kind, out var kind);
            document = customer.RequestDocumentUpload(kind, request.ContentType, request.Size, timeProvider);
        }
        catch (DomainException rejected)
        {
            return Result<DocumentUploadResponse>.Conflict(rejected.Message);
        }

        if (!await unitOfWork.SaveChangesAsync(cancellationToken))
        {
            return Result<DocumentUploadResponse>.Error("The document could not be saved.");
        }

        // Signed only after the document is recorded: a URL never exists for a document the service does not know.
        var upload = storage.CreateUploadUrl(DocumentObjectKeys.For(customer.Id, document.Id), document.ContentType);

        return Result<DocumentUploadResponse>.Success(
            new DocumentUploadResponse(document.Id, upload.Url, upload.Headers, upload.ExpiresAt));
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
