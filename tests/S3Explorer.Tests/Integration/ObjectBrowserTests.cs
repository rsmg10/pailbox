using S3Explorer.Core.Browsing;
using Shouldly;

namespace S3Explorer.Tests.Integration;

[Collection(MinioCollection.Name)]
public class ObjectBrowserTests(MinioFixture minio)
{
    [Fact]
    public async Task Lists_one_level_with_folders_first_and_hides_the_folder_placeholder()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "docs/");               // placeholder created by "new folder"
        await minio.PutAsync(bucket, "docs/a.txt", "aaa");
        await minio.PutAsync(bucket, "docs/sub/b.txt");
        await minio.PutAsync(bucket, "root.txt");

        var browser = new ObjectBrowser(minio.Client);
        var root = await browser.ListAsync(bucket, "");
        var docs = await browser.ListAsync(bucket, "docs/");

        root.Entries.Select(e => (e.Name, e.IsFolder)).ShouldBe([("docs", true), ("root.txt", false)]);
        docs.Entries.Select(e => e.Key).ShouldBe(["docs/sub/", "docs/a.txt"]);
        docs.Entries.Single(e => e.Key == "docs/a.txt").Size.ShouldBe(3);
    }

    [Fact]
    public async Task Pages_through_large_folders()
    {
        var bucket = await minio.CreateBucketAsync();
        await Task.WhenAll(Enumerable.Range(0, 25).Select(i => minio.PutAsync(bucket, $"f/{i:D3}.txt")));
        var browser = new ObjectBrowser(minio.Client);

        var first = await browser.ListAsync(bucket, "f/", pageSize: 10);
        var second = await browser.ListAsync(bucket, "f/", first.NextToken, pageSize: 10);
        var third = await browser.ListAsync(bucket, "f/", second.NextToken, pageSize: 10);

        first.HasMore.ShouldBeTrue();
        third.HasMore.ShouldBeFalse();
        first.Entries.Concat(second.Entries).Concat(third.Entries).Select(e => e.Name).Distinct().Count().ShouldBe(25);
    }

    [Fact]
    public async Task Lists_buckets()
    {
        var bucket = await minio.CreateBucketAsync();

        var buckets = await new ObjectBrowser(minio.Client).ListBucketsAsync();

        buckets.Select(b => b.Name).ShouldContain(bucket);
    }

    [Fact]
    public async Task Search_finds_matching_names_anywhere_under_the_prefix()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "a/Invoice-2026.pdf");
        await minio.PutAsync(bucket, "a/b/old-invoice.pdf");
        await minio.PutAsync(bucket, "a/photo.png");
        await minio.PutAsync(bucket, "z/invoice.pdf");

        var results = await new ObjectBrowser(minio.Client).SearchAsync(bucket, "a/", "invoice");

        results.Select(r => r.Key).ShouldBe(["a/b/old-invoice.pdf", "a/Invoice-2026.pdf"], ignoreOrder: true);
    }
}
