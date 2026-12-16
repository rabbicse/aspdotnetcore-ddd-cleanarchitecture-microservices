using System.Net;
using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using KYC.Application.Abstractions.Documents;

namespace KYC.Documents.S3.Infrastructure;

/// <summary><see cref="IDocumentStorage"/> on S3 / MinIO.</summary>
/// <remarks>
/// Two clients: one for the service's own calls (<see cref="DocumentStorageOptions.ServiceUrl"/>) and one that only
/// signs URLs for clients (<see cref="DocumentStorageOptions.PublicUrl"/>); signing is local and makes no request.
/// </remarks>
public sealed class S3DocumentStorage : IDocumentStorage, IDisposable
{
    private readonly DocumentStorageOptions _options;
    private readonly AmazonS3Client _client;
    private readonly AmazonS3Client _signer;
    private readonly TimeProvider _clock;

    // AWSSDK.S3 3.7 presigns with the legacy SigV2 for a custom endpoint unless this process-wide switch is on; every S3
    // call in KYC is to this storage, and SigV4 is what MinIO and S3 expect.
    static S3DocumentStorage() => AWSConfigsS3.UseSignatureVersion4 = true;

    public S3DocumentStorage(DocumentStorageOptions options, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clock);

        if (options.ServiceUrl is null || string.IsNullOrEmpty(options.SecretKey))
        {
            throw new ArgumentException("Document storage needs Documents:S3:ServiceUrl and Documents:S3:SecretKey.", nameof(options));
        }

        _options = options;
        _clock = clock;
        _client = CreateClient(options.ServiceUrl, options);
        _signer = CreateClient(options.PublicUrl ?? options.ServiceUrl, options);
    }

    public bool IsAvailable => true;

    public PresignedUpload CreateUploadUrl(string objectKey, string contentType)
    {
        var expiresAt = _clock.GetUtcNow() + _options.UploadUrlLifetime;
        var url = _signer.GetPreSignedURL(new GetPreSignedUrlRequest
        {
            BucketName = _options.Bucket,
            Key = objectKey,
            Verb = HttpVerb.PUT,
            ContentType = contentType,
            Expires = expiresAt.UtcDateTime,
            Protocol = ProtocolOf(_options.PublicUrl ?? _options.ServiceUrl!),
        });

        return new PresignedUpload(
            new Uri(url),
            expiresAt,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Content-Type"] = contentType });
    }

    public PresignedDownload CreateDownloadUrl(string objectKey)
    {
        var expiresAt = _clock.GetUtcNow() + _options.DownloadUrlLifetime;
        var url = _signer.GetPreSignedURL(new GetPreSignedUrlRequest
        {
            BucketName = _options.Bucket,
            Key = objectKey,
            Verb = HttpVerb.GET,
            Expires = expiresAt.UtcDateTime,
            Protocol = ProtocolOf(_options.PublicUrl ?? _options.ServiceUrl!),
        });

        return new PresignedDownload(new Uri(url), expiresAt);
    }

    public async Task<StoredDocument?> GetMetadataAsync(string objectKey, CancellationToken cancellationToken)
    {
        try
        {
            var metadata = await _client.GetObjectMetadataAsync(_options.Bucket, objectKey, cancellationToken);
            return new StoredDocument(metadata.ContentLength, metadata.Headers.ContentType);
        }
        catch (AmazonS3Exception missing) when (missing.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public Task DeleteAsync(string objectKey, CancellationToken cancellationToken) =>
        _client.DeleteObjectAsync(_options.Bucket, objectKey, cancellationToken);

    public void Dispose()
    {
        _client.Dispose();
        _signer.Dispose();
    }

    private static AmazonS3Client CreateClient(Uri serviceUrl, DocumentStorageOptions options) =>
        new(
            new BasicAWSCredentials(options.AccessKey, options.SecretKey),
            new AmazonS3Config
            {
                ServiceURL = serviceUrl.ToString(),
                AuthenticationRegion = options.Region,
                // MinIO serves buckets by path (http://host:9000/bucket/key), not by subdomain.
                ForcePathStyle = true,
                // Checksums only when an operation requires them: S3-compatible servers vary in what they accept.
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            });

    private static Protocol ProtocolOf(Uri url) =>
        url.Scheme == Uri.UriSchemeHttp ? Protocol.HTTP : Protocol.HTTPS;
}

/// <summary>Stands in when no storage is configured: every document use case answers 503.</summary>
public sealed class UnavailableDocumentStorage : IDocumentStorage
{
    public bool IsAvailable => false;

    public PresignedUpload CreateUploadUrl(string objectKey, string contentType) => throw Unavailable();

    public PresignedDownload CreateDownloadUrl(string objectKey) => throw Unavailable();

    public Task<StoredDocument?> GetMetadataAsync(string objectKey, CancellationToken cancellationToken) => throw Unavailable();

    public Task DeleteAsync(string objectKey, CancellationToken cancellationToken) => throw Unavailable();

    private static InvalidOperationException Unavailable() => new(DocumentStorageMessages.Unavailable);
}
