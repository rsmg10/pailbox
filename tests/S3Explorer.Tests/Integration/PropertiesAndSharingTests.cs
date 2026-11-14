using Amazon.S3;
using S3Explorer.Core.Capabilities;
using S3Explorer.Core.Operations;
using S3Explorer.Core.Permissions;
using S3Explorer.Core.Sharing;
using Shouldly;

namespace S3Explorer.Tests.Integration;

[Collection(MinioCollection.Name)]
public class PropertiesAndSharingTests(MinioFixture minio)
{
    [Fact]
    public async Task Properties_include_headers_metadata_and_tags()
    {
        var bucket = await minio.CreateBucketAsync();
        var request = new Amazon.S3.Model.PutObjectRequest
        {
            BucketName = bucket, Key = "a.txt", ContentBody = "hello", ContentType = "text/plain",
        };
        request.Metadata.Add("x-amz-meta-owner", "radwan");
        request.Headers.CacheControl = "max-age=60";
        await minio.Client.PutObjectAsync(request);
        var service = new ObjectPropertiesService(minio.Client);
        await service.SetTagsAsync(bucket, "a.txt", new Dictionary<string, string> { ["team"] = "dev" });

        var properties = await service.GetAsync(bucket, "a.txt");

        properties.Size.ShouldBe(5);
        properties.ContentType.ShouldBe("text/plain");
        properties.CacheControl.ShouldBe("max-age=60");
        properties.Metadata.ShouldBe(new Dictionary<string, string> { ["owner"] = "radwan" });
        (await service.GetTagsAsync(bucket, "a.txt")).ShouldBe(new Dictionary<string, string> { ["team"] = "dev" });
    }

    [Fact]
    public async Task Metadata_update_rewrites_headers_and_keeps_the_body()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "a.bin", "data");
        var service = new ObjectPropertiesService(minio.Client);

        await service.UpdateMetadataAsync(bucket, "a.bin", new MetadataUpdate(
            ContentType: "application/pdf",
            CacheControl: "no-cache",
            ContentDisposition: "attachment; filename=\"report.pdf\"",
            ContentEncoding: null,
            Metadata: new Dictionary<string, string> { ["source"] = "s3x" }));

        var properties = await service.GetAsync(bucket, "a.bin");
        properties.ContentType.ShouldBe("application/pdf");
        properties.CacheControl.ShouldBe("no-cache");
        properties.ContentDisposition.ShouldBe("attachment; filename=\"report.pdf\"");
        properties.Metadata.ShouldBe(new Dictionary<string, string> { ["source"] = "s3x" });
        (await minio.BodyAsync(bucket, "a.bin")).ShouldBe("data");
    }

    [Fact]
    public async Task Presigned_get_downloads_without_credentials_and_can_force_a_file_name()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "docs/r.txt", "report");

        var url = await new Presigner(minio.Client).CreateUrlAsync(bucket, "docs/r.txt", TimeSpan.FromMinutes(5),
            downloadFileName: "Report 2026.txt");

        using var http = new HttpClient();
        using var response = await http.GetAsync(url);
        response.IsSuccessStatusCode.ShouldBeTrue();
        (await response.Content.ReadAsStringAsync()).ShouldBe("report");
        response.Content.Headers.ContentDisposition!.ToString().ShouldContain("Report 2026.txt");
    }

    [Fact]
    public async Task Presigned_put_lets_someone_upload_without_credentials()
    {
        var bucket = await minio.CreateBucketAsync();

        var url = await new Presigner(minio.Client).CreateUrlAsync(bucket, "inbox/u.txt", TimeSpan.FromMinutes(5), Amazon.S3.HttpVerb.PUT);
        using var http = new HttpClient();
        (await http.PutAsync(url, new StringContent("uploaded"))).IsSuccessStatusCode.ShouldBeTrue();

        (await minio.BodyAsync(bucket, "inbox/u.txt")).ShouldBe("uploaded");
    }

    [Fact]
    public async Task Presigned_urls_longer_than_seven_days_are_refused()
    {
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() =>
            new Presigner(minio.Client).CreateUrlAsync("b", "k", TimeSpan.FromDays(8)));
    }

    [Fact]
    public async Task Object_acl_reads_the_owner_grant()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "a.txt");

        var acl = await new AclService(minio.Client).GetObjectAclAsync(bucket, "a.txt");

        acl.Grants.ShouldContain(g => g.Permission == AclPermission.FullControl);
        acl.IsPublicRead.ShouldBeFalse();
    }

    [Fact]
    public async Task Changing_an_acl_on_a_provider_without_acls_says_so_clearly()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "a.txt");

        var error = await Should.ThrowAsync<FeatureNotSupportedException>(() =>
            new AclService(minio.Client).SetObjectCannedAclAsync(bucket, "a.txt", S3CannedACL.PublicRead));

        error.Capability.ShouldBe(Capability.ObjectAcl);
    }
}
