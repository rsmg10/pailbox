namespace S3Explorer.Core.Capabilities;

public enum Capability
{
    ListBuckets,
    ListObjects,
    PutObject,
    MultipartUpload,
    ServerSideCopy,
    MetadataReplace,
    ObjectTagging,
    PresignedGet,
    PresignedPut,
    ObjectAcl,
    BucketAcl,
    BucketPolicy,
    Versioning,
    Lifecycle,
    Cors,
    BatchDelete,
}

public enum CapabilityStatus
{
    Supported,

    /// <summary>The provider doesn't implement it, or accepts the call but silently ignores it.</summary>
    Unsupported,

    /// <summary>The API may exist, but these credentials aren't allowed to use it.</summary>
    Denied,

    /// <summary>Something unexpected went wrong; see the detail.</summary>
    Failed,

    /// <summary>Not attempted because a step it depends on failed.</summary>
    Skipped,
}

public sealed record CapabilityResult(Capability Capability, CapabilityStatus Status, string? Detail = null);

public sealed record CapabilityReport(string Bucket, DateTimeOffset ProbedAt, IReadOnlyList<CapabilityResult> Results)
{
    public CapabilityResult this[Capability capability] => Results.Single(r => r.Capability == capability);

    public bool Supports(Capability capability) => this[capability].Status == CapabilityStatus.Supported;

    /// <summary>Whether the UI should offer this feature: anything not known to be unsupported.</summary>
    public bool IsAvailable(Capability capability) =>
        Results.FirstOrDefault(r => r.Capability == capability) is not { Status: CapabilityStatus.Unsupported };

    public static bool Allows(CapabilityReport? report, Capability capability) => report?.IsAvailable(capability) ?? true;
}
