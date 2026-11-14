using Amazon.S3;
using S3Explorer.Core.Connections;
using Testcontainers.LocalStack;

namespace S3Explorer.Tests.Integration;

[CollectionDefinition(Name)]
public sealed class LocalStackCollection : ICollectionFixture<LocalStackFixture>
{
    public const string Name = "localstack";
}

/// <summary>
/// LocalStack implements the parts of S3 that MinIO doesn't (ACLs, CORS), so features gated by the
/// capability probe can still be tested end to end. Uses the cached 4.14 image (newer tags need an auth token).
/// </summary>
public sealed class LocalStackFixture : IAsyncLifetime
{
    private readonly LocalStackContainer _container = new LocalStackBuilder()
        .WithImage(Environment.GetEnvironmentVariable("S3X_TEST_LOCALSTACK_IMAGE") ?? "localstack/localstack:4.14")
        .WithEnvironment("SERVICES", "s3")
        .Build();

    public IAmazonS3 Client { get; private set; } = null!;

    public async Task<string> CreateBucketAsync()
    {
        var bucket = $"ls-{Guid.NewGuid():N}"[..30];
        await Client.PutBucketAsync(bucket);
        return bucket;
    }

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        var profile = new ConnectionProfile("localstack", new Uri(_container.GetConnectionString()), "test");
        Client = S3ClientFactory.Create(profile, "test");
    }

    public async Task DisposeAsync()
    {
        Client?.Dispose();
        await _container.DisposeAsync();
    }
}
