using S3Explorer.Core.Connections;
using S3Explorer.Core.Import;
using Shouldly;

namespace S3Explorer.Tests.Unit;

public class ImporterTests
{
    [Fact]
    public void Aws_profiles_merge_credentials_and_config()
    {
        const string credentials = """
            [default]
            aws_access_key_id = AKIADEFAULT
            aws_secret_access_key = secret-default

            [wasabi]
            aws_access_key_id=AKIAWASABI
            aws_secret_access_key=secret-wasabi
            """;
        const string config = """
            [default]
            region = eu-west-1

            [profile wasabi]
            region = eu-central-1
            endpoint_url = https://s3.eu-central-1.wasabisys.com
            s3 =
              addressing_style = path
            """;

        var imported = AwsConfigImporter.Parse(credentials, config);

        imported.Count.ShouldBe(2);
        var aws = imported.Single(i => i.Profile.Name == "aws-default");
        aws.Profile.ShouldBe(new ConnectionProfile("aws-default", new Uri("https://s3.eu-west-1.amazonaws.com"), "AKIADEFAULT",
            Region: "eu-west-1", Addressing: AddressingStyle.VirtualHosted));
        aws.SecretKey.ShouldBe("secret-default");

        var wasabi = imported.Single(i => i.Profile.Name == "aws-wasabi");
        wasabi.Profile.Endpoint.ShouldBe(new Uri("https://s3.eu-central-1.wasabisys.com"));
        wasabi.Profile.Addressing.ShouldBe(AddressingStyle.PathStyle);
        wasabi.SecretKey.ShouldBe("secret-wasabi");
    }

    [Fact]
    public void Aws_s3_section_endpoint_overrides_the_global_one()
    {
        const string credentials = "[x]\naws_access_key_id = A\naws_secret_access_key = S\n";
        const string config = "[profile x]\nendpoint_url = https://global.example\ns3 =\n  endpoint_url = https://s3.example\n";

        AwsConfigImporter.Parse(credentials, config).Single().Profile.Endpoint.ShouldBe(new Uri("https://s3.example"));
    }

    [Fact]
    public void Profiles_without_static_keys_are_skipped()
    {
        const string config = "[profile sso]\nsso_start_url = https://x\nregion = us-east-1\n";

        AwsConfigImporter.Parse("", config).ShouldBeEmpty();
    }

    [Fact]
    public void Rclone_s3_remotes_are_imported_and_other_types_ignored()
    {
        const string rclone = """
            [minio]
            type = s3
            provider = Minio
            access_key_id = minioadmin
            secret_access_key = minio-secret
            endpoint = http://localhost:9000
            region = us-east-1

            [r2]
            type = s3
            provider = Cloudflare
            access_key_id = R2KEY
            secret_access_key = r2-secret
            endpoint = https://acct.r2.cloudflarestorage.com
            region = auto

            [gdrive]
            type = drive
            """;

        var imported = RcloneConfigImporter.Parse(rclone);

        imported.Select(i => i.Profile.Name).ShouldBe(["rclone-minio", "rclone-r2"]);
        imported[0].Profile.ShouldBe(new ConnectionProfile("rclone-minio", new Uri("http://localhost:9000"), "minioadmin"));
        imported[1].Profile.Region.ShouldBe("auto");
        imported[1].SecretKey.ShouldBe("r2-secret");
    }

    [Fact]
    public void Rclone_aws_remote_without_endpoint_uses_the_regional_aws_endpoint()
    {
        const string rclone = "[s3]\ntype = s3\nprovider = AWS\naccess_key_id = A\nsecret_access_key = S\nregion = us-west-2\n";

        var profile = RcloneConfigImporter.Parse(rclone).Single().Profile;

        profile.Endpoint.ShouldBe(new Uri("https://s3.us-west-2.amazonaws.com"));
        profile.Addressing.ShouldBe(AddressingStyle.VirtualHosted);
    }
}
