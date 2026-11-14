using System.Net;
using Amazon.S3;
using S3Explorer.Core.Capabilities;
using Shouldly;

namespace S3Explorer.Tests.Unit;

public class S3ErrorClassifierTests
{
    private static AmazonS3Exception Error(string code, HttpStatusCode status) =>
        new("boom") { ErrorCode = code, StatusCode = status };

    [Theory]
    [InlineData("NotImplemented", HttpStatusCode.NotImplemented)]
    [InlineData("SomethingVendorSpecific", HttpStatusCode.NotImplemented)]
    [InlineData("NotImplemented", HttpStatusCode.BadRequest)]
    [InlineData("MethodNotAllowed", HttpStatusCode.MethodNotAllowed)]
    public void Not_implemented_errors_mean_the_provider_does_not_support_it(string code, HttpStatusCode status) =>
        S3ErrorClassifier.Classify(Error(code, status)).ShouldBe(CapabilityStatus.Unsupported);

    [Fact]
    public void Access_denied_means_the_credentials_lack_permission_not_that_the_feature_is_missing() =>
        S3ErrorClassifier.Classify(Error("AccessDenied", HttpStatusCode.Forbidden)).ShouldBe(CapabilityStatus.Denied);

    [Theory]
    [InlineData("NoSuchBucketPolicy")]
    [InlineData("NoSuchLifecycleConfiguration")]
    [InlineData("NoSuchCORSConfiguration")]
    [InlineData("NoSuchTagSet")]
    public void Nothing_configured_yet_still_means_the_api_exists(string code) =>
        S3ErrorClassifier.Classify(Error(code, HttpStatusCode.NotFound)).ShouldBe(CapabilityStatus.Supported);

    [Fact]
    public void Anything_else_is_a_failure() =>
        S3ErrorClassifier.Classify(Error("InternalError", HttpStatusCode.InternalServerError)).ShouldBe(CapabilityStatus.Failed);

    [Fact]
    public void Non_s3_exceptions_are_failures() =>
        S3ErrorClassifier.Classify(new HttpRequestException("connection refused")).ShouldBe(CapabilityStatus.Failed);
}
