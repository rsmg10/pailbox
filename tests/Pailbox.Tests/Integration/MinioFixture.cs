using Amazon.S3;
using Pailbox.Core.Connections;
using Testcontainers.Minio;

namespace Pailbox.Tests.Integration;

[CollectionDefinition(Name)]
public sealed class MinioCollection : ICollectionFixture<MinioFixture>
{
    public const string Name = "minio";
}

public sealed class MinioFixture : IAsyncLifetime
{
    // MinIO no longer publishes server images (Docker Hub and quay.io refuse pulls), so the tests use
    // Chainguard's public build. Override with PAILBOX_TEST_MINIO_IMAGE.
    private readonly MinioContainer _container = new MinioBuilder()
        .WithImage(Environment.GetEnvironmentVariable("PAILBOX_TEST_MINIO_IMAGE") ?? "cgr.dev/chainguard/minio:latest")
        .Build();

    public IAmazonS3 Client { get; private set; } = null!;
    public ConnectionProfile Profile { get; private set; } = null!;
    public string SecretKey => _container.GetSecretKey();

    public async Task<string> CreateVersionedBucketAsync()
    {
        var bucket = await CreateBucketAsync();
        await Client.PutBucketVersioningAsync(new Amazon.S3.Model.PutBucketVersioningRequest
        {
            BucketName = bucket,
            VersioningConfig = new Amazon.S3.Model.S3BucketVersioningConfig { Status = VersionStatus.Enabled },
        });
        return bucket;
    }

    public Task PutAsync(string bucket, string key, string body = "x") =>
        Client.PutObjectAsync(new Amazon.S3.Model.PutObjectRequest { BucketName = bucket, Key = key, ContentBody = body });

    public async Task<List<string>> KeysAsync(string bucket, string prefix = "")
    {
        var keys = new List<string>();
        string? token = null;
        do
        {
            var page = await Client.ListObjectsV2Async(new Amazon.S3.Model.ListObjectsV2Request { BucketName = bucket, Prefix = prefix, ContinuationToken = token });
            keys.AddRange((page.S3Objects ?? []).Select(o => o.Key));
            token = page.IsTruncated == true ? page.NextContinuationToken : null;
        } while (token != null);
        return keys.Order(StringComparer.Ordinal).ToList();
    }

    public async Task<string> BodyAsync(string bucket, string key)
    {
        using var response = await Client.GetObjectAsync(bucket, key);
        using var reader = new StreamReader(response.ResponseStream);
        return await reader.ReadToEndAsync();
    }

    public async Task<string> CreateBucketAsync()
    {
        var bucket = $"probe-{Guid.NewGuid():N}"[..30];
        await Client.PutBucketAsync(bucket);
        return bucket;
    }

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        Profile = new ConnectionProfile("minio", new Uri(_container.GetConnectionString()), _container.GetAccessKey());
        Client = S3ClientFactory.Create(Profile, _container.GetSecretKey());
    }

    public async Task DisposeAsync()
    {
        Client?.Dispose();
        await _container.DisposeAsync();
    }
}
