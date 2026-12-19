using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace MomentBee.Api.Storage;

public sealed class R2PhotoStorage(IConfiguration configuration) : IDisposable
{
    private IAmazonS3? client;
    private readonly object sync = new();

    public IReadOnlyList<string> MissingSettings
    {
        get
        {
            var required = new[]
            {
                "Storage:R2:AccountId", "Storage:R2:Bucket",
                "Storage:R2:AccessKeyId", "Storage:R2:SecretAccessKey"
            };
            return required.Where(key => string.IsNullOrWhiteSpace(configuration[key])).ToArray();
        }
    }

    public bool IsConfigured => MissingSettings.Count == 0;

    public string Bucket => configuration["Storage:R2:Bucket"] ?? string.Empty;

    public string CreateUploadUrl(string key, string contentType)
    {
        var request = new GetPreSignedUrlRequest
        {
            BucketName = Bucket, Key = key, Verb = HttpVerb.PUT,
            Expires = DateTime.UtcNow.AddMinutes(10), ContentType = contentType
        };
        return Client.GetPreSignedURL(request);
    }

    public string CreateDownloadUrl(string key, string? filename = null, string? contentType = null)
    {
        var request = new GetPreSignedUrlRequest
        {
            BucketName = Bucket, Key = key, Verb = HttpVerb.GET,
            Expires = DateTime.UtcNow.AddMinutes(15)
        };
        if (filename is not null)
        {
            var disposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("attachment") { FileNameStar = filename };
            request.ResponseHeaderOverrides = new ResponseHeaderOverrides
            {
                ContentType = contentType ?? "application/octet-stream", ContentDisposition = disposition.ToString()
            };
        }
        return Client.GetPreSignedURL(request);
    }

    public async Task CopyObjectToAsync(string key, Stream destination, CancellationToken cancellationToken)
    {
        using var response = await Client.GetObjectAsync(new GetObjectRequest { BucketName = Bucket, Key = key }, cancellationToken);
        await response.ResponseStream.CopyToAsync(destination, cancellationToken);
    }

    public async Task DownloadObjectToFileAsync(string key, string filePath, long maxBytes, CancellationToken cancellationToken)
    {
        using var response = await Client.GetObjectAsync(new GetObjectRequest { BucketName = Bucket, Key = key }, cancellationToken);
        if (response.ContentLength is < 1 || response.ContentLength > maxBytes)
            throw new InvalidDataException("The stored image exceeds the processing size limit.");

        await using var output = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            131072, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await response.ResponseStream.CopyToAsync(output, cancellationToken);
        if (output.Length != response.ContentLength)
            throw new InvalidDataException("The stored image size changed while it was being read.");
    }

    public async Task CopyObjectAsync(string sourceKey, string destinationKey, string contentType, CancellationToken cancellationToken)
    {
        await Client.CopyObjectAsync(new CopyObjectRequest
        {
            SourceBucket = Bucket,
            SourceKey = sourceKey,
            DestinationBucket = Bucket,
            DestinationKey = destinationKey,
            MetadataDirective = S3MetadataDirective.REPLACE,
            ContentType = contentType
        }, cancellationToken);
    }

    public async Task UploadOriginalAsync(string key, string filePath, string contentType, CancellationToken cancellationToken)
    {
        await using var input = File.OpenRead(filePath);
        await Client.PutObjectAsync(new PutObjectRequest
        {
            BucketName = Bucket, Key = key, InputStream = input, ContentType = contentType,
            DisablePayloadSigning = true, DisableDefaultChecksumValidation = true,
            Headers = { CacheControl = "private, no-store" }
        }, cancellationToken);
    }

    public async Task UploadImageAsync(string key, string filePath, CancellationToken cancellationToken)
    {
        await using var input = File.OpenRead(filePath);
        await Client.PutObjectAsync(new PutObjectRequest
        {
            BucketName = Bucket,
            Key = key,
            InputStream = input,
            ContentType = "image/webp",
            DisablePayloadSigning = true,
            DisableDefaultChecksumValidation = true,
            Headers = { CacheControl = "private, max-age=300" }
        }, cancellationToken);
    }

    public async Task UploadWebpAsync(string key, byte[] bytes, CancellationToken ct)
    {
        using var input = new MemoryStream(bytes, writable: false);
        await Client.PutObjectAsync(new PutObjectRequest
        {
            BucketName = Bucket, Key = key, InputStream = input, ContentType = "image/webp",
            DisablePayloadSigning = true, DisableDefaultChecksumValidation = true,
            Headers = { CacheControl = "private, max-age=300" }
        }, ct);
    }
    public Task DeleteObjectAsync(string key, CancellationToken cancellationToken) =>
        Client.DeleteObjectAsync(new DeleteObjectRequest { BucketName = Bucket, Key = key }, cancellationToken);

    public async Task DeletePhotoObjectsAsync(Guid eventId, Guid photoId, IEnumerable<string?> knownKeys, CancellationToken ct)
    {
        var keys = new HashSet<string>(knownKeys.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k!), StringComparer.Ordinal);
        var prefix = $"events/{eventId:N}/watermarks/";
        string? continuation = null;
        do
        {
            var page = await Client.ListObjectsV2Async(new ListObjectsV2Request
            {
                BucketName = Bucket, Prefix = prefix, ContinuationToken = continuation
            }, ct);
            foreach (var item in page.S3Objects ?? [])
                if (item.Key.Contains($"/{photoId:N}/", StringComparison.Ordinal)) keys.Add(item.Key);
            continuation = page.IsTruncated == true ? page.NextContinuationToken : null;
        } while (!string.IsNullOrEmpty(continuation));
        foreach (var key in keys) await DeleteObjectAsync(key, ct);
    }

    public async Task<bool> DeleteEventObjectsAsync(Guid eventId, CancellationToken cancellationToken)
    {
        var prefix = $"events/{eventId:N}/";
        // Re-list from the beginning after each deletion so continuation tokens cannot skip keys.
        for (var page = 0; page < 10; page++)
        {
            var result = await Client.ListObjectsV2Async(new ListObjectsV2Request
            {
                BucketName = Bucket, Prefix = prefix, MaxKeys = 1000
            }, cancellationToken);
            var keys = result.S3Objects?.Select(x => x.Key).Where(x => x is not null).ToArray() ?? [];
            if (keys.Length == 0) return true;
            await Parallel.ForEachAsync(keys, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken },
                async (key, ct) => await DeleteObjectAsync(key!, ct));
        }
        return false;
    }
    public async Task<ObjectMetadata?> GetMetadataAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            var result = await Client.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = Bucket, Key = key }, cancellationToken);
            return new ObjectMetadata(result.ContentLength, result.Headers.ContentType);
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    private IAmazonS3 Client
    {
        get
        {
            if (!IsConfigured) throw new InvalidOperationException("Cloudflare R2 is not configured. Set Storage__R2__AccountId, Bucket, AccessKeyId, and SecretAccessKey.");
            if (client is not null) return client;
            lock (sync)
            {
                if (client is not null) return client;
                var credentials = new BasicAWSCredentials(configuration["Storage:R2:AccessKeyId"], configuration["Storage:R2:SecretAccessKey"]);
                var config = new AmazonS3Config
                {
                    ServiceURL = $"https://{configuration["Storage:R2:AccountId"]}.r2.cloudflarestorage.com",
                    AuthenticationRegion = "auto",
                    ForcePathStyle = true
                };
                client = new AmazonS3Client(credentials, config);
                return client;
            }
        }
    }

    public void Dispose() => client?.Dispose();
    public sealed record ObjectMetadata(long SizeBytes, string? ContentType);
}
