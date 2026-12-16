using System.Net;
using System.Net.Http.Headers;
using KYC.Application.Abstractions.Documents;
using KYC.Documents.S3.Infrastructure;
using KYC.Infrastructure.IntegrationTests.Fixtures;

namespace KYC.Infrastructure.IntegrationTests;

/// <summary>The document storage adapter against a real MinIO: presigned URLs work with a plain HTTP client.</summary>
[Trait("Category", "Integration")]
public sealed class S3DocumentStorageTests(MinioFixture minio) : IClassFixture<MinioFixture>, IDisposable
{
    private readonly S3DocumentStorage _storage = new(minio.Options(), TimeProvider.System);
    private readonly HttpClient _http = new();

    private static string NewKey() => DocumentObjectKeys.For(Guid.NewGuid(), Guid.NewGuid());

    private async Task<HttpResponseMessage> PutAsync(PresignedUpload upload, byte[] body, string contentType)
    {
        using var content = new ByteArrayContent(body);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        return await _http.PutAsync(upload.Url, content);
    }

    [Fact]
    public async Task A_file_put_to_the_upload_url_is_seen_with_its_size_and_type_and_can_be_downloaded()
    {
        var key = NewKey();
        var body = "%PDF-1.7 test document"u8.ToArray();

        var upload = _storage.CreateUploadUrl(key, "application/pdf");
        using var put = await PutAsync(upload, body, upload.Headers["Content-Type"]);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        var stored = await _storage.GetMetadataAsync(key, CancellationToken.None);
        Assert.Equal(new StoredDocument(body.Length, "application/pdf"), stored);

        var download = _storage.CreateDownloadUrl(key);
        Assert.Equal(body, await _http.GetByteArrayAsync(download.Url));
    }

    [Fact]
    public async Task The_upload_url_refuses_a_different_content_type_than_it_was_signed_for()
    {
        var key = NewKey();
        var upload = _storage.CreateUploadUrl(key, "image/png");

        using var put = await PutAsync(upload, [1, 2, 3], "text/html");

        Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);
        Assert.Null(await _storage.GetMetadataAsync(key, CancellationToken.None));
    }

    [Fact]
    public async Task A_missing_object_has_no_metadata_and_deleting_it_is_harmless()
    {
        var key = NewKey();

        Assert.Null(await _storage.GetMetadataAsync(key, CancellationToken.None));
        await _storage.DeleteAsync(key, CancellationToken.None);
    }

    [Fact]
    public async Task A_deleted_object_is_gone()
    {
        var key = NewKey();
        var upload = _storage.CreateUploadUrl(key, "image/jpeg");
        using (await PutAsync(upload, [0xFF, 0xD8, 0xFF], "image/jpeg"))
        {
        }

        await _storage.DeleteAsync(key, CancellationToken.None);

        Assert.Null(await _storage.GetMetadataAsync(key, CancellationToken.None));
    }

    [Fact]
    public void Urls_are_signed_for_the_public_endpoint_when_one_is_set()
    {
        var options = minio.Options();
        options.PublicUrl = new Uri("http://files.example.test:19900");
        using var storage = new S3DocumentStorage(options, TimeProvider.System);

        var upload = storage.CreateUploadUrl(NewKey(), "image/png");

        Assert.Equal("files.example.test", upload.Url.Host);
        Assert.Equal(19900, upload.Url.Port);
        Assert.Contains("X-Amz-Algorithm=AWS4-HMAC-SHA256", upload.Url.Query, StringComparison.Ordinal);
        Assert.Contains("X-Amz-Signature=", upload.Url.Query, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        _storage.Dispose();
        _http.Dispose();
    }
}
