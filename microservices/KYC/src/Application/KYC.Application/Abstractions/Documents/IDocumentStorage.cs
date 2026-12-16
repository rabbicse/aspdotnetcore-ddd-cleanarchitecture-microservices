namespace KYC.Application.Abstractions.Documents;

/// <summary>
/// Object storage for customer documents (S3 / MinIO). The service never streams a document itself: clients upload
/// and download directly with short-lived presigned URLs, and the service only checks what arrived.
/// </summary>
public interface IDocumentStorage
{
    /// <summary>False when no storage is configured; document use cases then answer 503 and change nothing.</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// A URL that lets a client PUT one file at <paramref name="objectKey"/>. The client must send
    /// <see cref="PresignedUpload.Headers"/> with the request (the content type is part of the signature).
    /// </summary>
    PresignedUpload CreateUploadUrl(string objectKey, string contentType);

    /// <summary>A URL that lets a client GET the file at <paramref name="objectKey"/>.</summary>
    PresignedDownload CreateDownloadUrl(string objectKey);

    /// <summary>The stored file's size and content type, or <see langword="null"/> when nothing is stored there.</summary>
    Task<StoredDocument?> GetMetadataAsync(string objectKey, CancellationToken cancellationToken);

    /// <summary>Deletes the file at <paramref name="objectKey"/>. Deleting a missing file is not an error.</summary>
    Task DeleteAsync(string objectKey, CancellationToken cancellationToken);
}

/// <summary>A presigned upload: PUT the file to <see cref="Url"/> with <see cref="Headers"/> before <see cref="ExpiresAt"/>.</summary>
public sealed record PresignedUpload(Uri Url, DateTimeOffset ExpiresAt, IReadOnlyDictionary<string, string> Headers);

/// <summary>A presigned download: GET <see cref="Url"/> before <see cref="ExpiresAt"/>.</summary>
public sealed record PresignedDownload(Uri Url, DateTimeOffset ExpiresAt);

/// <summary>What storage holds for a document.</summary>
public sealed record StoredDocument(long Size, string? ContentType);

/// <summary>Messages shared by the document use cases.</summary>
public static class DocumentStorageMessages
{
    public const string Unavailable = "Document storage is not configured.";
}

/// <summary>Where a customer's documents live in storage.</summary>
public static class DocumentObjectKeys
{
    /// <summary>The object key of one document: <c>customers/{customerId}/documents/{documentId}</c>.</summary>
    /// <remarks>Ids only, never a file name: names can carry personal data, and the key shows up in storage logs.</remarks>
    public static string For(Guid customerId, Guid documentId) => $"customers/{customerId:D}/documents/{documentId:D}";
}
