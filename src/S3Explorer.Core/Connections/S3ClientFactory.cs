using Amazon.Runtime;
using Amazon.S3;

namespace S3Explorer.Core.Connections;

public static class S3ClientFactory
{
    public static IAmazonS3 Create(ConnectionProfile profile, string secretKey)
    {
        var config = new AmazonS3Config
        {
            ServiceURL = profile.Endpoint.ToString(),
            AuthenticationRegion = profile.Region,
            ForcePathStyle = profile.Addressing == AddressingStyle.PathStyle,
            UseHttp = profile.Endpoint.Scheme == Uri.UriSchemeHttp,
            // The SDK checksums every upload by default since 2025; many S3-compatible
            // providers reject or mis-handle those headers.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        };
        return new AmazonS3Client(new BasicAWSCredentials(profile.AccessKeyId, secretKey), config);
    }
}
