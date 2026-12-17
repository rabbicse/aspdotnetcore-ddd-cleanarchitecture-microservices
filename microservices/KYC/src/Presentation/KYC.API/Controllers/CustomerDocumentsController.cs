using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using KYC.API.Http;
using KYC.Application.Abstractions.Documents;
using KYC.Application.UseCases.Customers.Documents;
using Mehedi.Mediator;
using Microsoft.AspNetCore.Mvc;

namespace KYC.API.Controllers;

/// <summary>
/// A customer's documents (identity document, selfie, proof of address). Files never pass through the API: the
/// client uploads to and downloads from object storage with short-lived presigned URLs.
/// </summary>
/// <remarks>
/// Upload in three steps: <c>POST .../documents</c> (declare kind, type and size; get an upload URL), <c>PUT</c> the
/// file to that URL with the returned headers, then <c>POST .../documents/{documentId}/complete</c>. A customer (a token
/// without <c>kyc:read</c> or <c>kyc:review</c>) may use these only on their own customer; otherwise 403.
/// </remarks>
[ApiController]
[Route("api/customers/{customerId:guid}/documents")]
public class CustomerDocumentsController(IMediator mediator) : ControllerBase
{
    /// <summary>Starts a document upload and returns a presigned upload URL (HTTP 201).</summary>
    /// <param name="customerId">The customer.</param>
    /// <param name="request">The kind, content type and exact size of the file.</param>
    /// <param name="idempotencyKey">
    /// Optional key (1 to 200 characters), scoped to the caller. Retrying with the same key and body returns the same
    /// <c>documentId</c> (with a freshly signed URL while it is pending, and <c>Idempotency-Replayed: true</c>) instead
    /// of recording a second document.
    /// </param>
    /// <param name="cancellationToken">Aborted when the client disconnects.</param>
    /// <response code="201">The document is recorded as pending (or replayed). PUT the file to <c>uploadUrl</c> with <c>headers</c>.</response>
    /// <response code="400">The kind, content type, size or idempotency key is not allowed.</response>
    /// <response code="404">No customer has this id.</response>
    /// <response code="409">The customer was deleted or has too many documents; a request with the same key is in progress; or the key's document was already uploaded.</response>
    /// <response code="422">The idempotency key was used before for a different request.</response>
    /// <response code="503">Document storage is not configured.</response>
    [HttpPost]
    [Consumes(MediaTypeNames.Application.Json)]
    [ProducesResponseType<DocumentUploadResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> RequestUpload(
        Guid customerId,
        [FromBody, Required] DocumentUploadRequest request,
        [FromHeader(Name = IdempotencyKeyHeader.Name)] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IdempotencyKeyHeader.IsValid(idempotencyKey, ModelState))
        {
            return ValidationProblem(ModelState);
        }

        var result = await mediator.Send(
            new RequestDocumentUploadCommand(customerId, request.Kind, request.ContentType, request.Size, idempotencyKey),
            cancellationToken);

        return result.ToIdempotentActionResult(this, upload => Created((string?)null, upload));
    }

    /// <summary>Confirms an upload once the file is in storage (HTTP 204). Repeating it changes nothing.</summary>
    /// <param name="customerId">The customer.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="idempotencyKey">Optional key (1 to 200 characters); a retry with it gets <c>Idempotency-Replayed: true</c>.</param>
    /// <param name="cancellationToken">Aborted when the client disconnects.</param>
    /// <response code="204">The document is uploaded (or already was).</response>
    /// <response code="400">The idempotency key is invalid.</response>
    /// <response code="404">No such customer or document.</response>
    /// <response code="409">Nothing was uploaded yet, or the file's type or size differs from what was declared (the file is then deleted); or a request with the same key is in progress.</response>
    /// <response code="422">The idempotency key was used before for a different request.</response>
    /// <response code="503">Document storage is not configured.</response>
    [HttpPost("{documentId:guid}/complete")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> CompleteUpload(
        Guid customerId,
        Guid documentId,
        [FromHeader(Name = IdempotencyKeyHeader.Name)] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (!IdempotencyKeyHeader.IsValid(idempotencyKey, ModelState))
        {
            return ValidationProblem(ModelState);
        }

        var result = await mediator.Send(
            new CompleteDocumentUploadCommand(customerId, documentId, idempotencyKey), cancellationToken);

        return result.ToIdempotentActionResult(this, _ => NoContent());
    }

    /// <summary>A short-lived URL to download an uploaded document.</summary>
    /// <remarks>Read from the read model: a document is listed shortly after its upload is confirmed.</remarks>
    /// <response code="200">GET the file from <c>url</c> before <c>expiresAt</c>.</response>
    /// <response code="403">The customer belongs to another user (and the caller is not an operator).</response>
    /// <response code="404">No such customer, or no uploaded document with this id (yet).</response>
    /// <response code="503">Document storage is not configured.</response>
    [HttpGet("{documentId:guid}/download-url")]
    // Documents are personal data: the customer they belong to or an operator (checked by the use case: 403).
    [ProducesResponseType<PresignedDownload>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> GetDownloadUrl(Guid customerId, Guid documentId, CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetDocumentDownloadUrlQuery(customerId, documentId), cancellationToken);

        return result.ToActionResult(this);
    }
}

/// <summary>The document a client is about to upload.</summary>
/// <param name="Kind"><c>IdentityDocument</c>, <c>Selfie</c> or <c>ProofOfAddress</c>.</param>
/// <param name="ContentType"><c>image/jpeg</c>, <c>image/png</c> or <c>application/pdf</c>.</param>
/// <param name="Size">The exact file size in bytes (at most 10 MiB).</param>
public sealed record DocumentUploadRequest(string Kind, string ContentType, long Size);
