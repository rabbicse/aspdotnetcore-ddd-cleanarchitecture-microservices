using System.Collections.Concurrent;
using KYC.Application.Abstractions.Documents;

namespace KYC.API.Tests;

/// <summary>Stands in for S3 / MinIO: a dictionary of stored objects. <see cref="Put"/> plays the client's upload.</summary>
public sealed class FakeDocumentStorage : IDocumentStorage
{
    public const string BaseUrl = "https://storage.test/kyc-documents/";

    public ConcurrentDictionary<string, StoredDocument> Objects { get; } = new();

    /// <summary>Set to false to act as if no storage were configured.</summary>
    public bool IsAvailable { get; set; } = true;

    /// <summary>What a client's PUT to the upload URL would store.</summary>
    public void Put(Guid customerId, Guid documentId, long size, string contentType) =>
        Objects[DocumentObjectKeys.For(customerId, documentId)] = new StoredDocument(size, contentType);

    public PresignedUpload CreateUploadUrl(string objectKey, string contentType) =>
        new(new Uri(BaseUrl + objectKey + "?signature=upload"), DateTimeOffset.UtcNow.AddMinutes(15),
            new Dictionary<string, string> { ["Content-Type"] = contentType });

    public PresignedDownload CreateDownloadUrl(string objectKey) =>
        new(new Uri(BaseUrl + objectKey + "?signature=download"), DateTimeOffset.UtcNow.AddMinutes(5));

    public Task<StoredDocument?> GetMetadataAsync(string objectKey, CancellationToken cancellationToken) =>
        Task.FromResult(Objects.GetValueOrDefault(objectKey));

    public Task DeleteAsync(string objectKey, CancellationToken cancellationToken)
    {
        Objects.TryRemove(objectKey, out _);
        return Task.CompletedTask;
    }
}
