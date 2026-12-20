using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;

namespace JP.Api.Services;

/// <summary>
/// Stores photos in a Cloudflare R2 bucket (S3 compatible). The bucket is public behind
/// <c>PublicBaseUrl</c>, so the URLs we return are absolute and need no help from the API to be served.
/// </summary>
public class R2PhotoStorage : IPhotoStorage, IDisposable
{
    private readonly IAmazonS3 _s3;
    private readonly string _bucket;
    private readonly string _publicBaseUrl;

    public R2PhotoStorage(IOptions<PhotoStorageOptions> options)
    {
        var r2 = options.Value.R2;
        _bucket = r2.Bucket;
        _publicBaseUrl = r2.PublicBaseUrl.TrimEnd('/');

        _s3 = new AmazonS3Client(
            new BasicAWSCredentials(r2.AccessKeyId, r2.SecretAccessKey),
            new AmazonS3Config
            {
                ServiceURL = $"https://{r2.AccountId}.r2.cloudflarestorage.com",
                // R2 has no region of its own; "auto" is what Cloudflare documents
                AuthenticationRegion = "auto",
                ForcePathStyle = true
            });
    }

    public async Task<string> SaveAsync(Stream content, string extension, CancellationToken ct = default)
    {
        var key = BuildKey(extension);

        // The S3 API needs the size up front: the uploaded stream is seekable in practice, but copy if it is not.
        var body = content;
        MemoryStream? copy = null;
        if (!content.CanSeek)
        {
            copy = new MemoryStream();
            await content.CopyToAsync(copy, ct);
            copy.Position = 0;
            body = copy;
        }

        try
        {
            await _s3.PutObjectAsync(new PutObjectRequest
            {
                BucketName = _bucket,
                Key = key,
                InputStream = body,
                ContentType = ContentTypeFor(extension),
                // Files never change (a new upload gets a new name): browsers and the CDN may keep them for a year
                Headers = { CacheControl = "public, max-age=31536000, immutable" },
                // R2 does not support the streaming signature the SDK uses by default
                DisablePayloadSigning = true,
                DisableDefaultChecksumValidation = true
            }, ct);
        }
        finally
        {
            copy?.Dispose();
        }

        return PublicUrl(_publicBaseUrl, key);
    }

    public async Task DeleteAsync(string url, CancellationToken ct = default)
    {
        // Photos saved before R2 (relative "/uploads/..." URLs) are not in the bucket: nothing to delete
        if (TryGetKey(_publicBaseUrl, url) is not { } key) return;

        // S3 deletes are idempotent: a missing object is not an error
        await _s3.DeleteObjectAsync(_bucket, key, ct);
    }

    public void Dispose() => _s3.Dispose();

    /// <summary>A generated name: never reuse the client's file name, so no path traversal and no collision.</summary>
    public static string BuildKey(string extension) => $"{Guid.NewGuid():N}{extension.ToLowerInvariant()}";

    public static string PublicUrl(string publicBaseUrl, string key) => $"{publicBaseUrl.TrimEnd('/')}/{key}";

    /// <summary>
    /// The object key behind a public URL, or null when the URL is not one of ours.
    /// Only the last segment counts, so a crafted URL cannot reach another object.
    /// </summary>
    public static string? TryGetKey(string publicBaseUrl, string url)
    {
        var prefix = publicBaseUrl.TrimEnd('/') + "/";
        if (!url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;

        var key = Path.GetFileName(url[prefix.Length..]);
        return key.Length > 0 ? key : null;
    }

    public static string ContentTypeFor(string extension) => extension.ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".webp" => "image/webp",
        _ => "application/octet-stream"
    };
}
