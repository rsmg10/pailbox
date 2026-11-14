using Amazon.S3.Model;
using S3Explorer.Core.Buckets;
using S3Explorer.Core.Capabilities;
using Shouldly;

namespace S3Explorer.Tests.Integration;

[Collection(MinioCollection.Name)]
public class CapabilityProbeTests(MinioFixture minio)
{
    [Theory]
    [InlineData(Capability.ListBuckets)]
    [InlineData(Capability.ListObjects)]
    [InlineData(Capability.PutObject)]
    [InlineData(Capability.MultipartUpload)]
    [InlineData(Capability.ServerSideCopy)]
    [InlineData(Capability.MetadataReplace)]
    [InlineData(Capability.ObjectTagging)]
    [InlineData(Capability.PresignedGet)]
    [InlineData(Capability.PresignedPut)]
    [InlineData(Capability.BucketPolicy)]
    [InlineData(Capability.Versioning)]
    [InlineData(Capability.Lifecycle)]
    [InlineData(Capability.BatchDelete)]
    public async Task Minio_supports_the_core_s3_api(Capability capability)
    {
        var bucket = await minio.CreateBucketAsync();

        var report = await new CapabilityProbe(minio.Client).RunAsync(bucket);

        var result = report[capability];
        result.Status.ShouldBe(CapabilityStatus.Supported, result.Detail);
    }

    [Fact]
    public async Task Every_capability_gets_a_result()
    {
        var bucket = await minio.CreateBucketAsync();

        var report = await new CapabilityProbe(minio.Client).RunAsync(bucket);

        report.Results.Select(r => r.Capability).ShouldBe(Enum.GetValues<Capability>(), ignoreOrder: true);
        report.Bucket.ShouldBe(bucket);
    }

    [Fact]
    public async Task Probe_leaves_nothing_behind_in_the_bucket()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.Client.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "keep-me.txt", ContentBody = "user data" });

        await new CapabilityProbe(minio.Client).RunAsync(bucket);

        var listing = await minio.Client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket });
        (listing.S3Objects ?? []).Select(o => o.Key).ShouldBe(["keep-me.txt"]);
        var uploads = await minio.Client.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = bucket });
        (uploads.MultipartUploads ?? []).ShouldBeEmpty();
    }

    [Fact]
    public async Task Probe_does_not_change_bucket_level_settings()
    {
        var bucket = await minio.CreateBucketAsync();

        await new CapabilityProbe(minio.Client).RunAsync(bucket);

        var versioning = await minio.Client.GetBucketVersioningAsync(new GetBucketVersioningRequest { BucketName = bucket });
        versioning.VersioningConfig.Status.ShouldNotBe(Amazon.S3.VersionStatus.Enabled);
        (await minio.Client.GetBucketPolicyOrNullAsync(bucket)).ShouldBeNull();
    }

    [Fact]
    public async Task Bucket_without_a_policy_is_reported_as_having_none()
    {
        var bucket = await minio.CreateBucketAsync();

        var report = await new CapabilityProbe(minio.Client).RunAsync(bucket);

        report[Capability.BucketPolicy].Detail.ShouldBe("read-only check; no policy set");
    }
}
