using Pailbox.Core.Transfers;
using Shouldly;

namespace Pailbox.Tests.Integration;

[Collection(MinioCollection.Name)]
public sealed class TransferQueueTests(MinioFixture minio) : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pailbox-transfer-").FullName;

    private string LocalFile(string relative, string content)
    {
        var path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public async Task Uploads_a_file_with_progress_and_a_guessed_content_type()
    {
        var bucket = await minio.CreateBucketAsync();
        var queue = new TransferQueue(minio.Client);
        var updates = 0;
        queue.ItemUpdated += _ => Interlocked.Increment(ref updates);

        var item = queue.EnqueueUpload(LocalFile("page.html", "<html/>"), bucket, "site/page.html");
        await queue.WhenIdleAsync();

        item.State.ShouldBe(TransferState.Completed, item.Error);
        item.TransferredBytes.ShouldBe(7);
        updates.ShouldBeGreaterThan(0);
        (await minio.BodyAsync(bucket, "site/page.html")).ShouldBe("<html/>");
        (await minio.Client.GetObjectMetadataAsync(bucket, "site/page.html")).Headers.ContentType.ShouldBe("text/html");
    }

    [Fact]
    public async Task Large_files_upload_in_parts()
    {
        var bucket = await minio.CreateBucketAsync();
        var path = Path.Combine(_dir, "big.bin");
        await File.WriteAllBytesAsync(path, new byte[12 * 1024 * 1024]);
        var queue = new TransferQueue(minio.Client, new TransferOptions { PartSize = 5 * 1024 * 1024 });

        var item = queue.EnqueueUpload(path, bucket, "big.bin");
        await queue.WhenIdleAsync();

        item.State.ShouldBe(TransferState.Completed, item.Error);
        (await minio.Client.GetObjectMetadataAsync(bucket, "big.bin")).ETag.ShouldEndWith("-3\"");
    }

    [Fact]
    public async Task Uploading_a_directory_keeps_its_structure()
    {
        var bucket = await minio.CreateBucketAsync();
        LocalFile("site/index.html", "i");
        LocalFile("site/css/app.css", "c");

        var queue = new TransferQueue(minio.Client);

        var items = queue.EnqueueUploadDirectory(Path.Combine(_dir, "site"), bucket, "web/");
        await queue.WhenIdleAsync();

        items.ShouldAllBe(i => i.State == TransferState.Completed);
        (await minio.KeysAsync(bucket)).ShouldBe(["web/site/css/app.css", "web/site/index.html"]);
    }

    [Fact]
    public async Task Conflict_policies_on_upload()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "a.txt", "remote");
        var local = LocalFile("a.txt", "local");
        var queue = new TransferQueue(minio.Client);

        var skipped = queue.EnqueueUpload(local, bucket, "a.txt", ConflictPolicy.Skip);
        await queue.WhenIdleAsync();
        var renamed = queue.EnqueueUpload(local, bucket, "a.txt", ConflictPolicy.Rename);
        await queue.WhenIdleAsync();

        skipped.State.ShouldBe(TransferState.Skipped);
        (await minio.BodyAsync(bucket, "a.txt")).ShouldBe("remote");
        renamed.Key.ShouldBe("a (1).txt");
        (await minio.BodyAsync(bucket, "a (1).txt")).ShouldBe("local");
    }

    [Fact]
    public async Task Overwrite_if_different_skips_identical_files()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "same.txt", "abc");
        var queue = new TransferQueue(minio.Client);

        var same = queue.EnqueueUpload(LocalFile("same.txt", "abc"), bucket, "same.txt", ConflictPolicy.OverwriteIfDifferent);
        await queue.WhenIdleAsync();
        var changed = queue.EnqueueUpload(LocalFile("changed.txt", "xyz"), bucket, "same.txt", ConflictPolicy.OverwriteIfDifferent);
        await queue.WhenIdleAsync();

        same.State.ShouldBe(TransferState.Skipped);
        changed.State.ShouldBe(TransferState.Completed);
        (await minio.BodyAsync(bucket, "same.txt")).ShouldBe("xyz");
    }

    [Fact]
    public async Task Downloads_a_folder_to_disk()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "photos/", "");
        await minio.PutAsync(bucket, "photos/a.jpg", "A");
        await minio.PutAsync(bucket, "photos/2026/b.jpg", "B");
        var queue = new TransferQueue(minio.Client);
        var target = Path.Combine(_dir, "out");

        var items = await queue.EnqueueDownloadPrefixAsync(bucket, "photos/", target);
        await queue.WhenIdleAsync();

        items.Count.ShouldBe(2);
        File.ReadAllText(Path.Combine(target, "photos", "a.jpg")).ShouldBe("A");
        File.ReadAllText(Path.Combine(target, "photos", "2026", "b.jpg")).ShouldBe("B");
        Directory.GetFiles(target, "*.pailbox-part", SearchOption.AllDirectories).ShouldBeEmpty();
    }

    [Fact]
    public async Task Cancelled_downloads_leave_no_partial_file_and_can_be_retried()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.Client.PutObjectAsync(new Amazon.S3.Model.PutObjectRequest
        {
            BucketName = bucket, Key = "slow.bin", InputStream = new MemoryStream(new byte[400_000]),
        });
        var limiter = new BandwidthLimiter { BytesPerSecond = 100_000 };
        var queue = new TransferQueue(minio.Client, new TransferOptions { Limiter = limiter });
        var target = Path.Combine(_dir, "slow.bin");

        var item = queue.EnqueueDownload(bucket, "slow.bin", target);
        await WaitUntil(() => item.TransferredBytes > 0);
        queue.Cancel(item);
        await queue.WhenIdleAsync();

        item.State.ShouldBe(TransferState.Cancelled);
        File.Exists(target).ShouldBeFalse();
        File.Exists(target + ".pailbox-part").ShouldBeFalse();

        limiter.BytesPerSecond = 0;
        queue.Retry(item);
        await queue.WhenIdleAsync();
        item.State.ShouldBe(TransferState.Completed, item.Error);
        new FileInfo(target).Length.ShouldBe(400_000);
    }

    [Fact]
    public async Task Failures_are_reported_on_the_item_not_thrown()
    {
        var queue = new TransferQueue(minio.Client);

        var item = queue.EnqueueDownload("no-such-bucket-pail", "a.txt", Path.Combine(_dir, "a.txt"));
        await queue.WhenIdleAsync();

        item.State.ShouldBe(TransferState.Failed);
        item.Error.ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public async Task Runs_at_most_max_parallel_transfers_at_once()
    {
        var bucket = await minio.CreateBucketAsync();
        var limiter = new BandwidthLimiter { BytesPerSecond = 200_000 };
        var queue = new TransferQueue(minio.Client, new TransferOptions { MaxParallel = 2, Limiter = limiter });
        var peak = 0;
        queue.ItemUpdated += _ => peak = Math.Max(peak, queue.Items.Count(i => i.State == TransferState.Running));

        for (var i = 0; i < 5; i++) queue.EnqueueUpload(LocalFile($"p{i}.bin", new string('p', 50_000)), bucket, $"p{i}.bin");
        await queue.WhenIdleAsync();

        queue.Items.ShouldAllBe(i => i.State == TransferState.Completed, string.Join("; ", queue.Items.Select(i => $"{i.State} {i.Error}")));
        peak.ShouldBe(2);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException();
            await Task.Delay(20);
        }
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
