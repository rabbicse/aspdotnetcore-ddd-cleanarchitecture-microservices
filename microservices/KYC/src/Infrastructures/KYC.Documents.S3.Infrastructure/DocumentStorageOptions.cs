using System.ComponentModel.DataAnnotations;

namespace KYC.Documents.S3.Infrastructure;

/// <summary>Where customer documents are stored: an S3-compatible service (MinIO in compose). Section <c>Documents:S3</c>.</summary>
/// <remarks>
/// The secret key must come from an environment variable or user-secrets (<c>Documents__S3__SecretKey</c>; compose
/// passes <c>KYC_DOCUMENTS_S3_SECRET</c>), never appsettings.
/// </remarks>
public sealed class DocumentStorageOptions
{
    public const string SectionName = "Documents:S3";

    /// <summary>The S3 endpoint the service itself calls, e.g. <c>http://minio:9000</c>. Unset: document storage is off.</summary>
    public Uri? ServiceUrl { get; set; }

    /// <summary>
    /// The S3 endpoint clients reach, used in presigned URLs, e.g. <c>http://localhost:19900</c>. Defaults to
    /// <see cref="ServiceUrl"/>. The host is part of the signature, so a URL cannot be rewritten after signing.
    /// </summary>
    public Uri? PublicUrl { get; set; }

    [Required]
    public string Bucket { get; set; } = "kyc-documents";

    [Required]
    public string AccessKey { get; set; } = "kyc-documents";

    public string? SecretKey { get; set; }

    /// <summary>The signing region. MinIO accepts any; it defaults to <c>us-east-1</c>.</summary>
    [Required]
    public string Region { get; set; } = "us-east-1";

    /// <summary>How long an upload URL works.</summary>
    [Range(typeof(TimeSpan), "00:01:00", "01:00:00")]
    public TimeSpan UploadUrlLifetime { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>How long a download URL works.</summary>
    [Range(typeof(TimeSpan), "00:00:30", "01:00:00")]
    public TimeSpan DownloadUrlLifetime { get; set; } = TimeSpan.FromMinutes(5);
}
