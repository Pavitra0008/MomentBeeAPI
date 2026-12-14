using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace MomentBee.Api.Storage;

public sealed class R2PhotoStorage(IConfiguration configuration) : IDisposable
{
    private IAmazonS3? client;
    private readonly object sync = new();

    public bool IsConfigured => !string.IsNullOrWhiteSpace(configuration["Storage:R2:AccountId"])
        && !string.IsNullOrWhiteSpace(configuration["Storage:R2:Bucket"])
        && !string.IsNullOrWhiteSpace(configuration["Storage:R2:AccessKeyId"])
        && !string.IsNullOrWhiteSpace(configuration["Storage:R2:SecretAccessKey"]);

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

    public string CreateDownloadUrl(string key)
    {
        var request = new GetPreSignedUrlRequest
        {
            BucketName = Bucket, Key = key, Verb = HttpVerb.GET,
            Expires = DateTime.UtcNow.AddMinutes(15)
        };
        return Client.GetPreSignedURL(request);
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
