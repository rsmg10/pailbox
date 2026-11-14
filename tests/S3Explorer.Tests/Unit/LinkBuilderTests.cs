using S3Explorer.Core.Connections;
using S3Explorer.Core.Sharing;
using Shouldly;

namespace S3Explorer.Tests.Unit;

public class LinkBuilderTests
{
    private static readonly ConnectionProfile PathStyle =
        new("p", new Uri("https://s3.example.ly"), "AK", PublicBaseUrl: new Uri("https://cdn.example.ly/media/"));

    private static readonly ConnectionProfile Virtual =
        new("v", new Uri("https://s3.eu-west-1.amazonaws.com"), "AK", Region: "eu-west-1", Addressing: AddressingStyle.VirtualHosted);

    [Fact]
    public void S3_uri() => LinkBuilder.S3Uri("b", "a/b c.txt").ShouldBe("s3://b/a/b c.txt");

    [Fact]
    public void Path_style_object_url_escapes_each_segment_but_keeps_slashes() =>
        new LinkBuilder(PathStyle).ObjectUrl("bucket", "a dir/r&d #1.txt")
            .ShouldBe("https://s3.example.ly/bucket/a%20dir/r%26d%20%231.txt");

    [Fact]
    public void Virtual_hosted_object_url_puts_the_bucket_in_the_host() =>
        new LinkBuilder(Virtual).ObjectUrl("bucket", "k.txt").ShouldBe("https://bucket.s3.eu-west-1.amazonaws.com/k.txt");

    [Fact]
    public void Public_url_uses_the_custom_domain() =>
        new LinkBuilder(PathStyle).PublicUrl("bucket", "img/a b.png").ShouldBe("https://cdn.example.ly/media/img/a%20b.png");

    [Fact]
    public void Public_url_is_null_without_a_custom_domain() =>
        new LinkBuilder(Virtual).PublicUrl("bucket", "k").ShouldBeNull();

    [Fact]
    public void Aws_cli_command_includes_the_custom_endpoint() =>
        new LinkBuilder(PathStyle).AwsCliCopyCommand("bucket", "a b.txt")
            .ShouldBe("aws s3 cp 's3://bucket/a b.txt' . --endpoint-url https://s3.example.ly");

    [Fact]
    public void Aws_cli_command_omits_the_endpoint_on_aws() =>
        new LinkBuilder(Virtual).AwsCliCopyCommand("bucket", "k").ShouldBe("aws s3 cp 's3://bucket/k' . --region eu-west-1");

    [Fact]
    public void Single_quotes_in_keys_are_shell_escaped() =>
        new LinkBuilder(Virtual).AwsCliCopyCommand("b", "it's.txt").ShouldBe("aws s3 cp 's3://b/it'\\''s.txt' . --region eu-west-1");
}
