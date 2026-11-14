using S3Explorer.Core.Capabilities;
using Shouldly;

namespace S3Explorer.Tests.Unit;

public class CapabilityCacheTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"s3x-cap-{Guid.NewGuid():N}.json");

    [Fact]
    public void Reports_are_kept_per_profile_and_bucket()
    {
        var report = new CapabilityReport("media", DateTimeOffset.UnixEpoch,
            [new CapabilityResult(Capability.ObjectAcl, CapabilityStatus.Unsupported, "NotImplemented")]);

        new CapabilityCache(_path).Save("alaan", report);
        var cache = new CapabilityCache(_path);

        cache.Find("alaan", "media")!.Supports(Capability.ObjectAcl).ShouldBeFalse();
        cache.Find("alaan", "other").ShouldBeNull();
        cache.Find("minio", "media").ShouldBeNull();
    }

    [Fact]
    public void Unknown_capabilities_count_as_available_until_probed()
    {
        var report = new CapabilityReport("media", DateTimeOffset.UnixEpoch, []);

        report.IsAvailable(Capability.Cors).ShouldBeTrue();
        CapabilityReport.Allows(null, Capability.Cors).ShouldBeTrue();
    }

    [Fact]
    public void A_failed_write_marks_the_capability_unsupported_from_then_on()
    {
        var cache = new CapabilityCache(_path);
        cache.Save("minio", new CapabilityReport("media", DateTimeOffset.UnixEpoch,
            [new CapabilityResult(Capability.Cors, CapabilityStatus.Supported, "read-only check")]));

        cache.MarkUnsupported("minio", "media", Capability.Cors, "NotImplemented");
        cache.MarkUnsupported("minio", "never-probed", Capability.ObjectAcl, "NotImplemented");

        new CapabilityCache(_path).Find("minio", "media")!.IsAvailable(Capability.Cors).ShouldBeFalse();
        new CapabilityCache(_path).Find("minio", "never-probed")!.IsAvailable(Capability.ObjectAcl).ShouldBeFalse();
    }

    public void Dispose() => File.Delete(_path);
}
