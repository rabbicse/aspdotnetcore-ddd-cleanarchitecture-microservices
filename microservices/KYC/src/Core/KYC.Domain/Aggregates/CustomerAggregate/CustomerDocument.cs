using KYC.Domain.Enums;
using KYC.Domain.SeedWork;

namespace KYC.Domain.Aggregates.CustomerAggregate;

/// <summary>
/// A file a customer supplies for verification (identity document, selfie, proof of address). Part of the
/// <see cref="Customer"/> aggregate: only the customer creates and changes its documents.
/// </summary>
/// <remarks>
/// The aggregate holds the document's metadata, never its bytes. The file goes straight from the client to object
/// storage; <see cref="Customer.CompleteDocumentUpload"/> confirms that what arrived is what was declared.
/// </remarks>
public sealed class CustomerDocument : Entity<Guid>
{
    /// <summary>Required by EF Core. Not usable from application code.</summary>
    private CustomerDocument()
    {
        ContentType = null!;
    }

    internal CustomerDocument(Guid id, DocumentKind kind, string contentType, long size, DateTime requestedAt) : base(id)
    {
        Kind = kind;
        ContentType = contentType;
        Size = size;
        Status = DocumentStatus.Pending;
        RequestedAt = requestedAt;
    }

    public DocumentKind Kind { get; private set; }

    /// <summary>The media type the file was declared with (and, once uploaded, was stored with).</summary>
    public string ContentType { get; private set; }

    /// <summary>The size in bytes the file was declared with (and, once uploaded, has).</summary>
    public long Size { get; private set; }

    public DocumentStatus Status { get; private set; }

    /// <summary>When the upload was requested (UTC).</summary>
    public DateTime RequestedAt { get; private set; }

    /// <summary>When the upload was confirmed (UTC); null while <see cref="Status"/> is <see cref="DocumentStatus.Pending"/>.</summary>
    public DateTime? UploadedAt { get; private set; }

    internal void MarkUploaded(DateTime uploadedAt)
    {
        Status = DocumentStatus.Uploaded;
        UploadedAt = uploadedAt;
    }
}
