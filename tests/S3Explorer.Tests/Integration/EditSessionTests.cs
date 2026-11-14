using S3Explorer.Core.Editing;
using Shouldly;

namespace S3Explorer.Tests.Integration;

[Collection(MinioCollection.Name)]
public sealed class EditSessionTests(MinioFixture minio) : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("s3x-edit-").FullName;

    [Fact]
    public async Task Saving_the_local_copy_uploads_it_back()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "notes/todo.md", "- one");
        using var session = await EditSession.StartAsync(minio.Client, bucket, "notes/todo.md", _dir, TimeSpan.FromMilliseconds(200));
        var uploaded = new TaskCompletionSource();
        session.Uploaded += () => uploaded.TrySetResult();

        File.ReadAllText(session.LocalPath).ShouldBe("- one");
        Path.GetFileName(session.LocalPath).ShouldBe("todo.md");
        await File.WriteAllTextAsync(session.LocalPath, "- one\n- two");

        await uploaded.Task.WaitAsync(TimeSpan.FromSeconds(10));
        (await minio.BodyAsync(bucket, "notes/todo.md")).ShouldBe("- one\n- two");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
