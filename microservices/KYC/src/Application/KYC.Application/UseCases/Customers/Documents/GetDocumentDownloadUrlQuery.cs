using FluentValidation;
using KYC.Application.Abstractions.Documents;
using KYC.Application.UseCases.Customers.Repositories;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Mediator;

namespace KYC.Application.UseCases.Customers.Documents;

/// <summary>A short-lived URL to download an uploaded document.</summary>
/// <remarks>
/// Reads the read model, like every query: a document becomes downloadable once its upload has been projected
/// (eventual consistency, ADR 0005).
/// </remarks>
public sealed record GetDocumentDownloadUrlQuery(Guid CustomerId, Guid DocumentId) : IRequest<Result<PresignedDownload>>;

public sealed class GetDocumentDownloadUrlQueryValidator : AbstractValidator<GetDocumentDownloadUrlQuery>
{
    public GetDocumentDownloadUrlQueryValidator()
    {
        RuleFor(query => query.CustomerId).NotEmpty();
        RuleFor(query => query.DocumentId).NotEmpty();
    }
}

public sealed class GetDocumentDownloadUrlQueryHandler(ICustomerQueryRepository customers, IDocumentStorage storage)
    : IRequestHandler<GetDocumentDownloadUrlQuery, Result<PresignedDownload>>
{
    public async Task<Result<PresignedDownload>> Handle(GetDocumentDownloadUrlQuery request, CancellationToken cancellationToken)
    {
        if (!storage.IsAvailable)
        {
            return Result<PresignedDownload>.Unavailable(DocumentStorageMessages.Unavailable);
        }

        var customer = await customers.GetByIdAsync(request.CustomerId, cancellationToken);
        if (customer is null || !customer.Documents.Any(d => d.DocumentId == request.DocumentId))
        {
            return Result<PresignedDownload>.NotFound(
                $"No uploaded document {request.DocumentId} found for customer {request.CustomerId}");
        }

        return Result<PresignedDownload>.Success(
            storage.CreateDownloadUrl(DocumentObjectKeys.For(request.CustomerId, request.DocumentId)));
    }
}
