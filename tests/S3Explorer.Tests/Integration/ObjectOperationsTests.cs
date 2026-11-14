using S3Explorer.Core.Operations;
using Shouldly;

namespace S3Explorer.Tests.Integration;

[Collection(MinioCollection.Name)]
public class ObjectOperationsTests(MinioFixture minio)
{
    private ObjectOperations Ops => new(minio.Client);

    [Fact]
    public async Task Create_folder_writes_a_placeholder_key()
    {
        var bucket = await minio.CreateBucketAsync();

        var key = await Ops.CreateFolderAsync(bucket, "a/", "new");

        key.ShouldBe("a/new/");
        (await minio.KeysAsync(bucket)).ShouldBe(["a/new/"]);
    }

    [Fact]
    public async Task Deleting_a_folder_deletes_everything_under_it_in_batches()
    {
        var bucket = await minio.CreateBucketAsync();
        await Task.WhenAll(Enumerable.Range(0, 1205).Select(i => minio.PutAsync(bucket, $"big/{i}.txt")));
        await minio.PutAsync(bucket, "keep.txt");
        await minio.PutAsync(bucket, "bigger/keep.txt"); // shares a name prefix but is a different folder

        var deleted = await Ops.DeleteAsync(bucket, ["big/"]);

        deleted.ShouldBe(1205);
        (await minio.KeysAsync(bucket)).ShouldBe(["bigger/keep.txt", "keep.txt"]);
    }

    [Fact]
    public async Task Copy_is_server_side_and_keeps_metadata()
    {
        var bucket = await minio.CreateBucketAsync();
        var target = await minio.CreateBucketAsync();
        await minio.Client.PutObjectAsync(new Amazon.S3.Model.PutObjectRequest
        {
            BucketName = bucket, Key = "a.json", ContentBody = "{}", ContentType = "application/json",
        });

        await Ops.CopyAsync(bucket, "a.json", target, "copies/a.json");

        (await minio.BodyAsync(target, "copies/a.json")).ShouldBe("{}");
        (await minio.Client.GetObjectMetadataAsync(target, "copies/a.json")).Headers.ContentType.ShouldBe("application/json");
        (await minio.KeysAsync(bucket)).ShouldBe(["a.json"]);
    }

    [Fact]
    public async Task Copying_a_folder_copies_it_recursively_into_the_destination()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "src/");
        await minio.PutAsync(bucket, "src/a.txt");
        await minio.PutAsync(bucket, "src/x/b.txt");

        var count = await Ops.CopyAsync(bucket, "src/", bucket, "dst/src/");

        count.ShouldBe(3, string.Join(",", await minio.KeysAsync(bucket)));
        (await minio.KeysAsync(bucket, "dst/")).ShouldBe(["dst/src/", "dst/src/a.txt", "dst/src/x/b.txt"]);
    }

    [Fact]
    public async Task Copying_a_folder_into_itself_is_refused()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "src/a.txt");

        await Should.ThrowAsync<InvalidOperationException>(() => Ops.CopyAsync(bucket, "src/", bucket, "src/inner/"));
    }

    [Fact]
    public async Task Copy_refuses_to_overwrite_unless_asked()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "a.txt", "new");
        await minio.PutAsync(bucket, "b.txt", "old");

        await Should.ThrowAsync<DestinationExistsException>(() => Ops.CopyAsync(bucket, "a.txt", bucket, "b.txt"));
        await Ops.CopyAsync(bucket, "a.txt", bucket, "b.txt", overwrite: true);

        (await minio.BodyAsync(bucket, "b.txt")).ShouldBe("new");
    }

    [Fact]
    public async Task Move_copies_then_deletes_the_source()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "in/a.txt", "a");
        await minio.PutAsync(bucket, "in/b/c.txt", "c");

        await Ops.MoveAsync(bucket, "in/", bucket, "out/in/");

        (await minio.KeysAsync(bucket)).ShouldBe(["out/in/a.txt", "out/in/b/c.txt"]);
    }

    [Fact]
    public async Task Rename_keeps_the_object_in_its_folder()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "a/old.txt", "body");

        var key = await Ops.RenameAsync(bucket, "a/old.txt", "new.txt");

        key.ShouldBe("a/new.txt");
        (await minio.KeysAsync(bucket)).ShouldBe(["a/new.txt"]);
        (await minio.BodyAsync(bucket, "a/new.txt")).ShouldBe("body");
    }

    [Fact]
    public async Task Renaming_a_folder_moves_its_contents()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "a/old/x.txt");

        var key = await Ops.RenameAsync(bucket, "a/old/", "new");

        key.ShouldBe("a/new/");
        (await minio.KeysAsync(bucket)).ShouldBe(["a/new/x.txt"]);
    }

    [Fact]
    public async Task Large_objects_are_copied_with_multipart_copy()
    {
        var bucket = await minio.CreateBucketAsync();
        var body = new string('z', 11 * 1024 * 1024);
        await minio.PutAsync(bucket, "big.bin", body);
        var ops = new ObjectOperations(minio.Client, multipartCopyThreshold: 5 * 1024 * 1024, copyPartSize: 5 * 1024 * 1024);

        await ops.CopyAsync(bucket, "big.bin", bucket, "big-copy.bin");

        var head = await minio.Client.GetObjectMetadataAsync(bucket, "big-copy.bin");
        head.ContentLength.ShouldBe(body.Length);
        head.ETag.ShouldEndWith("-3\"");   // multipart ETags carry the part count
        (await minio.BodyAsync(bucket, "big-copy.bin")).ShouldBe(body);
    }
}
