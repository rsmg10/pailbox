using S3Explorer.Core.Sync;
using S3Explorer.Core.Transfers;
using Shouldly;

namespace S3Explorer.Tests.Integration;

[Collection(MinioCollection.Name)]
public sealed class SyncTests(MinioFixture minio) : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("s3x-sync-").FullName;

    private void Local(string relative, string content, DateTime? modified = null)
    {
        var path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        if (modified is { } m) File.SetLastWriteTimeUtc(path, m);
    }

    [Fact]
    public async Task Upload_plan_lists_new_and_changed_files_and_is_a_dry_run()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "site/same.txt", "same");
        await minio.PutAsync(bucket, "site/changed.txt", "old");
        await minio.PutAsync(bucket, "site/extra.txt", "x");
        Local("same.txt", "same", DateTime.UtcNow.AddDays(-1));
        Local("changed.txt", "new content");
        Local("sub/new.txt", "n");

        var plan = await new SyncPlanner(minio.Client).PlanAsync(
            new SyncRequest(_dir, bucket, "site/", SyncDirection.Upload, DeleteExtraneous: true));

        plan.Actions.Select(a => (a.Kind, a.RelativePath)).ShouldBe([
            (SyncActionKind.Upload, "changed.txt"),
            (SyncActionKind.DeleteRemote, "extra.txt"),
            (SyncActionKind.Upload, "sub/new.txt"),
        ], ignoreOrder: true);
        (await minio.KeysAsync(bucket)).Count.ShouldBe(3); // planning changed nothing
    }

    [Fact]
    public async Task Running_an_upload_plan_makes_the_remote_match_and_a_second_plan_is_empty()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "site/extra.txt", "x");
        Local("a.txt", "a");
        Local("b/c.txt", "c");
        var planner = new SyncPlanner(minio.Client);
        var request = new SyncRequest(_dir, bucket, "site/", SyncDirection.Upload, DeleteExtraneous: true);

        var result = await new SyncRunner(minio.Client, new TransferQueue(minio.Client)).RunAsync(await planner.PlanAsync(request));

        result.Failed.ShouldBe(0);
        (await minio.KeysAsync(bucket)).ShouldBe(["site/a.txt", "site/b/c.txt"]);
        (await planner.PlanAsync(request)).Actions.ShouldBeEmpty();
    }

    [Fact]
    public async Task Download_sync_brings_remote_changes_down_and_is_stable()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "data/one.txt", "1");
        await minio.PutAsync(bucket, "data/deep/two.txt", "2");
        Local("stale.txt", "delete me");
        var planner = new SyncPlanner(minio.Client);
        var request = new SyncRequest(_dir, bucket, "data/", SyncDirection.Download, DeleteExtraneous: true);

        await new SyncRunner(minio.Client, new TransferQueue(minio.Client)).RunAsync(await planner.PlanAsync(request));

        File.ReadAllText(Path.Combine(_dir, "deep", "two.txt")).ShouldBe("2");
        File.Exists(Path.Combine(_dir, "stale.txt")).ShouldBeFalse();
        (await planner.PlanAsync(request)).Actions.ShouldBeEmpty();
    }

    [Fact]
    public async Task Checksum_mode_catches_same_size_edits()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "s/a.txt", "aaaa");
        Local("a.txt", "bbbb", DateTime.UtcNow.AddDays(-1)); // same size, older: size+time would skip it

        var bySize = await new SyncPlanner(minio.Client).PlanAsync(new SyncRequest(_dir, bucket, "s/", SyncDirection.Upload));
        var byChecksum = await new SyncPlanner(minio.Client).PlanAsync(
            new SyncRequest(_dir, bucket, "s/", SyncDirection.Upload, Compare: CompareMode.Checksum));

        bySize.Actions.ShouldBeEmpty();
        byChecksum.Actions.ShouldHaveSingleItem().RelativePath.ShouldBe("a.txt");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
