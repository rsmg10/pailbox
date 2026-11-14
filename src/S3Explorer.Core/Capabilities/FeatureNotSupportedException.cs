using Amazon.S3;

namespace S3Explorer.Core.Capabilities;

/// <summary>The provider doesn't implement this S3 feature (as opposed to a permission or network problem).</summary>
public sealed class FeatureNotSupportedException(Capability capability, string message, Exception inner)
    : Exception($"This storage provider doesn't support {capability}: {message}", inner)
{
    public Capability Capability { get; } = capability;

    /// <summary>Runs an S3 call, turning "not implemented" responses into <see cref="FeatureNotSupportedException"/>.</summary>
    public static async Task<T> Guard<T>(Capability capability, Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (AmazonS3Exception e) when (S3ErrorClassifier.Classify(e) == CapabilityStatus.Unsupported)
        {
            throw new FeatureNotSupportedException(capability, e.Message, e);
        }
    }

    public static Task Guard(Capability capability, Func<Task> call) =>
        Guard(capability, async () => { await call(); return true; });
}
