using S3Explorer.Core.Versions;
using Shouldly;

namespace S3Explorer.Tests.Integration;

[Collection(MinioCollection.Name)]
public class VersionTests(MinioFixture minio)
{
    [Fact]
    public async Task Lists_versions_newest_first_and_restores_an_old_one()
    {
        var bucket = await minio.CreateVersionedBucketAsync();
        await minio.PutAsync(bucket, "a.txt", "v1");
        await minio.PutAsync(bucket, "a.txt", "v2");
        await minio.PutAsync(bucket, "ab.txt", "other"); // same name prefix, must not appear
        var service = new VersionService(minio.Client);

        var versions = await service.ListAsync(bucket, "a.txt");

        versions.Count.ShouldBe(2);
        versions[0].IsLatest.ShouldBeTrue();
        await service.RestoreAsync(bucket, "a.txt", versions[1].VersionId);

        (await minio.BodyAsync(bucket, "a.txt")).ShouldBe("v1");
        (await service.ListAsync(bucket, "a.txt")).Count.ShouldBe(3);
    }

    [Fact]
    public async Task Deleted_objects_can_be_found_and_undeleted()
    {
        var bucket = await minio.CreateVersionedBucketAsync();
        await minio.PutAsync(bucket, "d/gone.txt", "precious");
        await minio.PutAsync(bucket, "d/here.txt");
        await minio.Client.DeleteObjectAsync(bucket, "d/gone.txt");
        var service = new VersionService(minio.Client);

        (await service.ListDeletedAsync(bucket, "d/")).ShouldBe(["d/gone.txt"]);
        await service.UndeleteAsync(bucket, "d/gone.txt");

        (await minio.BodyAsync(bucket, "d/gone.txt")).ShouldBe("precious");
        (await service.ListDeletedAsync(bucket, "d/")).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_version_can_be_deleted_permanently()
    {
        var bucket = await minio.CreateVersionedBucketAsync();
        await minio.PutAsync(bucket, "a.txt", "v1");
        await minio.PutAsync(bucket, "a.txt", "v2");
        var service = new VersionService(minio.Client);
        var old = (await service.ListAsync(bucket, "a.txt"))[1];

        await service.DeletePermanentlyAsync(bucket, "a.txt", old.VersionId);

        (await service.ListAsync(bucket, "a.txt")).Select(v => v.VersionId).ShouldNotContain(old.VersionId);
    }
}
