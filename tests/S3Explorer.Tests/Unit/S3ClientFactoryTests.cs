using Amazon.Runtime;
using Amazon.S3;
using S3Explorer.Core.Connections;
using Shouldly;

namespace S3Explorer.Tests.Unit;

public class S3ClientFactoryTests
{
    [Fact]
    public void Path_style_profile_targets_the_custom_endpoint()
    {
        var profile = new ConnectionProfile("alaan", new Uri("https://s3.example.ly"), "AKIA", Addressing: AddressingStyle.PathStyle);

        var config = (AmazonS3Config)S3ClientFactory.Create(profile, "secret").Config;

        config.ServiceURL.ShouldStartWith("https://s3.example.ly");
        config.ForcePathStyle.ShouldBeTrue();
    }

    [Fact]
    public void Virtual_hosted_profile_does_not_force_path_style()
    {
        var profile = new ConnectionProfile("aws", new Uri("https://s3.eu-west-1.amazonaws.com"), "AKIA",
            Region: "eu-west-1", Addressing: AddressingStyle.VirtualHosted);

        var config = (AmazonS3Config)S3ClientFactory.Create(profile, "secret").Config;

        config.ForcePathStyle.ShouldBeFalse();
        config.AuthenticationRegion.ShouldBe("eu-west-1");
    }

    [Fact]
    public void Checksums_are_only_sent_when_required_so_s3_compatible_providers_accept_uploads()
    {
        // AWS SDKs from 2025 on add CRC checksums to every upload by default, which many
        // S3-compatible providers reject. Only AWS itself requires them on these calls.
        var profile = new ConnectionProfile("minio", new Uri("http://localhost:9000"), "minio");

        var config = (AmazonS3Config)S3ClientFactory.Create(profile, "secret").Config;

        config.RequestChecksumCalculation.ShouldBe(RequestChecksumCalculation.WHEN_REQUIRED);
        config.ResponseChecksumValidation.ShouldBe(ResponseChecksumValidation.WHEN_REQUIRED);
    }
}
