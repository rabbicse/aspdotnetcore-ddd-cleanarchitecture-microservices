using Amazon.Runtime;
using Amazon.S3;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using KYC.Documents.S3.Infrastructure;

namespace KYC.Infrastructure.IntegrationTests.Fixtures;

/// <summary>
/// One MinIO container per test class, the same image as the compose <c>minio</c> overlay, with the documents bucket
/// created. Tests sign with the root credentials; the least-privilege user is compose's concern (minio-init.sh).
/// </summary>
public sealed class MinioFixture : IAsyncLifetime
{
    private const int Port = 9000;
    private const string User = "minio-test-root";
    private const string Password = "minio-test-password";
    public const string Bucket = "kyc-documents";

    private readonly IContainer _container =
        new ContainerBuilder(Environment.GetEnvironmentVariable("KYC_TEST_MINIO_IMAGE") ?? "pgsty/minio:RELEASE.2026-08-04T00-00-00Z")
            .WithCommand("server", "/data")
            .WithEnvironment("MINIO_ROOT_USER", User)
            .WithEnvironment("MINIO_ROOT_PASSWORD", Password)
            .WithPortBinding(Port, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request =>
                request.ForPort(Port).ForPath("/minio/health/ready")))
            .Build();

    public Uri ServiceUrl => new($"http://{_container.Hostname}:{_container.GetMappedPublicPort(Port)}");

    public DocumentStorageOptions Options() => new()
    {
        ServiceUrl = ServiceUrl,
        Bucket = Bucket,
        AccessKey = User,
        SecretKey = Password,
    };

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        using var admin = new AmazonS3Client(new BasicAWSCredentials(User, Password), new AmazonS3Config
        {
            ServiceURL = ServiceUrl.ToString(),
            ForcePathStyle = true,
            AuthenticationRegion = "us-east-1",
        });
        await admin.PutBucketAsync(Bucket);
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();
}
