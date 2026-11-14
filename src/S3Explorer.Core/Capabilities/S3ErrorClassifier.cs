using System.Net;
using Amazon.S3;

namespace S3Explorer.Core.Capabilities;

public static class S3ErrorClassifier
{
    /// <summary>Error codes that mean "the API works, there's just nothing configured".</summary>
    private static readonly HashSet<string> NotConfiguredCodes =
    [
        "NoSuchBucketPolicy",
        "NoSuchLifecycleConfiguration",
        "NoSuchCORSConfiguration",
        "NoSuchTagSet",
        "ServerSideEncryptionConfigurationNotFoundError",
    ];

    public static CapabilityStatus Classify(Exception exception)
    {
        if (exception is not AmazonS3Exception s3) return CapabilityStatus.Failed;

        if (s3.ErrorCode is { } code && NotConfiguredCodes.Contains(code)) return CapabilityStatus.Supported;
        if (s3.ErrorCode is "NotImplemented" or "MethodNotAllowed"
            || s3.StatusCode is HttpStatusCode.NotImplemented or HttpStatusCode.MethodNotAllowed)
            return CapabilityStatus.Unsupported;
        if (s3.ErrorCode == "AccessDenied" || s3.StatusCode == HttpStatusCode.Forbidden) return CapabilityStatus.Denied;

        return CapabilityStatus.Failed;
    }

    public static string Describe(Exception exception) => exception is AmazonS3Exception s3
        ? $"{s3.ErrorCode ?? ((int)s3.StatusCode).ToString()}: {s3.Message}"
        : $"{exception.GetType().Name}: {exception.Message}";
}
