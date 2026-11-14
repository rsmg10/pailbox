using Amazon.S3;
using S3Explorer.Core.Connections;
using Testcontainers.Minio;

namespace S3Explorer.Tests.Integration;

public sealed class MinioFixture : IAsyncLifetime
{
    // minio/minio is no longer pullable from Docker Hub; this uses a locally cached copy.
    // Override with S3X_TEST_MINIO_IMAGE (e.g. a mirror) on machines without one.
    private readonly MinioContainer _container = new MinioBuilder()
        .WithImage(Environment.GetEnvironmentVariable("S3X_TEST_MINIO_IMAGE") ?? "minio/minio:latest")
        .Build();

    public IAmazonS3 Client { get; private set; } = null!;

    public async Task<string> CreateBucketAsync()
    {
        var bucket = $"probe-{Guid.NewGuid():N}"[..30];
        await Client.PutBucketAsync(bucket);
        return bucket;
    }

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        var profile = new ConnectionProfile("minio", new Uri(_container.GetConnectionString()), _container.GetAccessKey());
        Client = S3ClientFactory.Create(profile, _container.GetSecretKey());
    }

    public async Task DisposeAsync()
    {
        Client?.Dispose();
        await _container.DisposeAsync();
    }
}
