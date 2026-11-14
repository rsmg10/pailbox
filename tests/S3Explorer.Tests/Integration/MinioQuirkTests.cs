using S3Explorer.Core.Buckets;
using S3Explorer.Core.Capabilities;
using Shouldly;

namespace S3Explorer.Tests.Integration;

[Collection(MinioCollection.Name)]
public class MinioQuirkTests(MinioFixture minio)
{
    [Fact]
    public async Task Cors_write_support_matches_what_the_probe_reports()
    {
        var bucket = await minio.CreateBucketAsync();
        var report = await new CapabilityProbe(minio.Client, new ProbeOptions { TestBucketWrites = true }).RunAsync(bucket);

        Exception? writeError = null;
        try { await new BucketSettingsService(minio.Client).PutCorsAsync(bucket, [new(["*"], ["GET"], [], [], null)]); }
        catch (Exception e) { writeError = e; }

        (writeError is FeatureNotSupportedException).ShouldBe(!report.IsAvailable(Capability.Cors),
            $"probe: {report[Capability.Cors].Status} {report[Capability.Cors].Detail}; write: {writeError?.Message}");
    }

    [Fact]
    public async Task Write_checks_put_the_original_bucket_settings_back()
    {
        var bucket = await minio.CreateBucketAsync();
        var settings = new BucketSettingsService(minio.Client);
        var policy = PolicyTemplates.PublicRead(bucket, "pub/");
        await settings.PutPolicyAsync(bucket, policy);
        var lifecycleBefore = await settings.GetLifecycleAsync(bucket);
        var policyBefore = await settings.GetPolicyAsync(bucket);

        var report = await new CapabilityProbe(minio.Client, new ProbeOptions { TestBucketWrites = true }).RunAsync(bucket);

        report[Capability.BucketPolicy].Status.ShouldBe(CapabilityStatus.Supported);
        report[Capability.Lifecycle].Status.ShouldBe(CapabilityStatus.Supported);
        (await settings.GetPolicyAsync(bucket)).ShouldBe(policyBefore);
        (await settings.GetLifecycleAsync(bucket)).ShouldBe(lifecycleBefore);
    }
}
