using S3Explorer.Core.Connections;
using S3Explorer.Desktop.Tests.Infrastructure;
using S3Explorer.Desktop.ViewModels;
using S3Explorer.Tests.Integration;
using Shouldly;

namespace S3Explorer.Desktop.Tests.ViewModels;

[Collection(MinioCollection.Name)]
public sealed class MainWindowViewModelTests(MinioFixture minio) : IDisposable
{
    private readonly TestApp _app = new();

    [Fact]
    public async Task Selecting_a_profile_connects_and_selecting_a_bucket_opens_it()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "hello.txt");
        _app.AddProfile(minio.Profile, minio.SecretKey);
        using var main = new MainWindowViewModel(_app.Services);

        await main.ConnectAsync(main.Profiles.Single());
        main.IsConnected.ShouldBeTrue();
        main.Buckets.Select(b => b.Name).ShouldContain(bucket);

        await main.OpenBucketAsync(main.Buckets.Single(b => b.Name == bucket));
        main.Browser.ShouldNotBeNull().VisibleEntries.Select(e => e.Name).ShouldBe(["hello.txt"]);
        _app.Services.Settings.Load().LastProfile.ShouldBe("minio");
    }

    [Fact]
    public async Task A_single_saved_connection_is_opened_on_startup()
    {
        _app.AddProfile(minio.Profile, minio.SecretKey);

        using var main = new MainWindowViewModel(_app.Services);

        main.SelectedProfile.ShouldNotBeNull().Name.ShouldBe("minio");
        await Wait.Until(() => main.IsConnected);
    }

    [Fact]
    public async Task Bad_credentials_show_a_readable_error_and_stay_disconnected()
    {
        _app.AddProfile(minio.Profile with { Name = "wrong", AccessKeyId = "nope" }, "bad-secret");
        using var main = new MainWindowViewModel(_app.Services);

        await main.ConnectAsync(main.Profiles.Single());

        main.IsConnected.ShouldBeFalse();
        main.ErrorMessage.ShouldNotBeNull();
        main.Status.ShouldBe("Couldn't connect to wrong.");
    }

    [Fact]
    public async Task Missing_secret_is_explained()
    {
        _app.Services.Profiles.Upsert(new ConnectionProfile("nosecret", minio.Profile.Endpoint, "k"));
        using var main = new MainWindowViewModel(_app.Services);

        await main.ConnectAsync(main.Profiles.Single());

        main.ErrorMessage.ShouldNotBeNull().ShouldContain("No secret key saved");
    }

    [Fact]
    public async Task Create_probe_and_force_delete_a_bucket()
    {
        _app.AddProfile(minio.Profile, minio.SecretKey);
        using var main = new MainWindowViewModel(_app.Services);
        await main.ConnectAsync(main.Profiles.Single());
        var name = $"ui-{Guid.NewGuid():N}"[..20];

        var session = main.Session;
        _app.Dialogs.PromptAnswers.Enqueue(name);
        await main.CreateBucketCommand.ExecuteAsync(null);
        main.Buckets.Select(b => b.Name).ShouldContain(name);
        main.Session.ShouldBeSameAs(session); // no reconnect, so running transfers aren't cancelled
        main.SelectedBucket = main.Buckets.Single(b => b.Name == name);
        await Wait.Until(() => main.Browser?.Bucket == name);

        await main.ProbeBucketCommand.ExecuteAsync(null);
        main.Status.ShouldContain("ObjectAcl");
        await minio.PutAsync(name, "file.txt");

        _app.Dialogs.ConfirmAnswers.Enqueue(true);
        _app.Dialogs.PromptAnswers.Enqueue(name);   // type the name to confirm
        await main.DeleteBucketCommand.ExecuteAsync(null);

        _app.Dialogs.Asked.ShouldContain(a => a.Contains("isn't empty"));
        (await minio.Client.ListBucketsAsync()).Buckets!.Select(b => b.BucketName).ShouldNotContain(name);
    }

    [Fact]
    public async Task Adding_a_profile_through_the_editor_selects_it()
    {
        using var main = new MainWindowViewModel(_app.Services);
        _app.Dialogs.OnDialog = dialog =>
        {
            var editor = (ProfileEditorViewModel)dialog;
            editor.Name = "fresh";
            editor.Endpoint = minio.Profile.Endpoint.ToString();
            editor.AccessKeyId = minio.Profile.AccessKeyId;
            editor.SecretKey = minio.SecretKey;
            editor.SaveCommand.Execute(null);
            return Task.FromResult(editor.Result);
        };

        await main.AddProfileCommand.ExecuteAsync(null);

        main.SelectedProfile.ShouldNotBeNull().Name.ShouldBe("fresh");
        await Wait.Until(() => main.IsConnected);
    }

    public void Dispose() => _app.Dispose();
}
