using Amazon.S3;
using S3Explorer.Core.Buckets;
using S3Explorer.Core.Capabilities;
using S3Explorer.Core.Connections;
using S3Explorer.Core.Import;
using S3Explorer.Desktop.Services;
using S3Explorer.Desktop.Tests.Infrastructure;
using S3Explorer.Desktop.ViewModels;
using S3Explorer.Tests.Integration;
using Shouldly;

namespace S3Explorer.Desktop.Tests.ViewModels;

[Collection(MinioCollection.Name)]
public sealed class DialogViewModelTests(MinioFixture minio) : IDisposable
{
    private readonly TestApp _app = new();

    private ConnectionSession Session() =>
        new(minio.Profile, S3ClientFactory.Create(minio.Profile, minio.SecretKey), _app.Services.Capabilities, new AppSettings());

    [Fact]
    public async Task Inspector_shows_and_saves_metadata_and_tags()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "a.txt", "hello");
        var inspector = new InspectorViewModel(Session(), _app.Services, bucket, "a.txt");

        await inspector.LoadAsync();
        inspector.SizeText.ShouldBe("5 B (5 bytes)");
        inspector.ContentType = "text/plain; charset=utf-8";
        inspector.AddMetadataCommand.Execute(null);
        inspector.Metadata[0].Key = "Owner";
        inspector.Metadata[0].Value = "dev-team";
        await inspector.SaveMetadataCommand.ExecuteAsync(null);

        inspector.ErrorMessage.ShouldBeNull();
        var head = await minio.Client.GetObjectMetadataAsync(bucket, "a.txt");
        head.Headers.ContentType.ShouldBe("text/plain; charset=utf-8");
        head.Metadata["x-amz-meta-owner"].ShouldBe("dev-team");

        inspector.AddTagCommand.Execute(null);
        inspector.Tags[0].Key = "env";
        inspector.Tags[0].Value = "prod";
        await inspector.SaveTagsCommand.ExecuteAsync(null);
        (await minio.Client.GetObjectTaggingAsync(new() { BucketName = bucket, Key = "a.txt" })).Tagging.ShouldHaveSingleItem().Value.ShouldBe("prod");
    }

    [Fact]
    public async Task Inspector_explains_missing_acl_support_and_remembers_it()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "a.txt");
        var session = Session();
        var inspector = new InspectorViewModel(session, _app.Services, bucket, "a.txt");
        await inspector.LoadAsync();

        inspector.SelectedCannedAcl = S3CannedACL.PublicRead;
        await inspector.ApplyCannedAclCommand.ExecuteAsync(null);

        inspector.ErrorMessage.ShouldNotBeNull().ShouldContain("doesn't support ObjectAcl");
        session.CapabilitiesFor(bucket)!.IsAvailable(Capability.ObjectAcl).ShouldBeFalse();

        var reopened = new InspectorViewModel(session, _app.Services, bucket, "a.txt");
        await reopened.LoadAsync();
        reopened.AclAvailable.ShouldBeFalse();
        reopened.AclMessage.ShouldNotBeNull().ShouldContain("bucket policy");
    }

    [Fact]
    public async Task Inspector_lists_and_restores_versions()
    {
        var bucket = await minio.CreateVersionedBucketAsync();
        await minio.PutAsync(bucket, "a.txt", "v1");
        await minio.PutAsync(bucket, "a.txt", "v2");
        var inspector = new InspectorViewModel(Session(), _app.Services, bucket, "a.txt");
        await inspector.LoadAsync();

        inspector.Versions.Count.ShouldBe(2);
        inspector.Versions[0].Label.ShouldBe("current");
        _app.Dialogs.ConfirmAnswers.Enqueue(true);
        await inspector.RestoreVersionCommand.ExecuteAsync(inspector.Versions[1]);

        (await minio.BodyAsync(bucket, "a.txt")).ShouldBe("v1");
        inspector.Versions.Count.ShouldBe(3);
    }

    [Fact]
    public async Task Bucket_settings_policy_lifecycle_versioning_and_unsupported_cors()
    {
        var bucket = await minio.CreateBucketAsync();
        var session = Session();
        var settings = new BucketSettingsViewModel(session, _app.Services, bucket);
        await settings.LoadAsync();
        settings.Versioning.ShouldBe(VersioningState.Off);

        settings.PolicyText = "{ broken";
        settings.PolicyError.ShouldNotBeNull();
        settings.ApplyTemplateCommand.Execute(settings.PolicyTemplates[1]);
        settings.PolicyError.ShouldBeNull();
        await settings.SavePolicyCommand.ExecuteAsync(null);
        (await session.Buckets.GetPolicyAsync(bucket)).ShouldNotBeNull().ShouldContain($"{bucket}/public/*");

        settings.AddLifecycleRuleCommand.Execute(null);
        settings.LifecycleRules[0].Prefix = "tmp/";
        await settings.SaveLifecycleCommand.ExecuteAsync(null);
        settings.LifecycleMessage.ShouldBeNull();
        (await session.Buckets.GetLifecycleAsync(bucket)).ShouldHaveSingleItem().Prefix.ShouldBe("tmp/");

        await settings.EnableVersioningCommand.ExecuteAsync(null);
        settings.Versioning.ShouldBe(VersioningState.Enabled);

        settings.AddCorsRuleCommand.Execute(null);
        await settings.SaveCorsCommand.ExecuteAsync(null);
        settings.CorsMessage.ShouldNotBeNull().ShouldContain("doesn't support Cors");
        session.CapabilitiesFor(bucket)!.IsAvailable(Capability.Cors).ShouldBeFalse();
    }

    [Fact]
    public async Task Lifecycle_rules_are_validated_before_saving()
    {
        var bucket = await minio.CreateBucketAsync();
        var settings = new BucketSettingsViewModel(Session(), _app.Services, bucket);
        await settings.LoadAsync();

        settings.AddLifecycleRuleCommand.Execute(null);
        settings.LifecycleRules[0].ExpirationDays = null;
        await settings.SaveLifecycleCommand.ExecuteAsync(null);

        settings.LifecycleMessage.ShouldNotBeNull().ShouldContain("at least one action");
    }

    [Fact]
    public async Task Presigned_download_and_upload_links_work()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "share.txt", "shared");
        using var http = new HttpClient();

        var download = new PresignViewModel(Session(), _app.Services, bucket, "share.txt");
        await download.CopyUrlCommand.ExecuteAsync(null);
        _app.Clipboard.Text.ShouldBe(download.Url);
        (await http.GetStringAsync(download.Url)).ShouldBe("shared");

        var upload = new PresignViewModel(Session(), _app.Services, bucket, "inbox/new.txt", upload: true);
        upload.SelectedExpiry = upload.ExpiryOptions.Last();
        upload.CustomHours = 3;
        upload.Expiry.ShouldBe(TimeSpan.FromHours(3));
        await upload.GenerateCommand.ExecuteAsync(null);
        (await http.PutAsync(upload.Url, new StringContent("from a stranger"))).IsSuccessStatusCode.ShouldBeTrue();
        (await minio.BodyAsync(bucket, "inbox/new.txt")).ShouldBe("from a stranger");
    }

    [Fact]
    public async Task Sync_previews_then_runs()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "site/old.html");
        var local = _app.LocalDir("site");
        File.WriteAllText(Path.Combine(local, "index.html"), "<h1>hi</h1>");
        var session = Session();
        var sync = new SyncViewModel(session, _app.Services, bucket, "site/") { LocalDirectory = local, DeleteExtraneous = true };

        await sync.PlanCommand.ExecuteAsync(null);
        sync.Actions.Select(a => (a.Kind, a.Path)).ShouldBe([("↑ upload", "index.html"), ("✕ delete in bucket", "old.html")], ignoreOrder: true);
        (await minio.KeysAsync(bucket)).ShouldBe(["site/old.html"]); // dry run

        _app.Dialogs.ConfirmAnswers.Enqueue(true);
        await sync.RunCommand.ExecuteAsync(null);
        sync.Summary.ShouldBe("Done: 1 transferred, 1 deleted.");
        (await minio.KeysAsync(bucket)).ShouldBe(["site/index.html"]);
    }

    [Fact]
    public async Task Profile_editor_validates_tests_probes_and_saves_the_secret_outside_the_profile_file()
    {
        var bucket = await minio.CreateBucketAsync();
        var editor = new ProfileEditorViewModel(_app.Services);

        editor.SaveCommand.Execute(null);
        editor.ErrorMessage.ShouldBe("Give the connection a name.");

        editor.SelectedPreset = editor.Presets.Single(p => p.Name == "Cloudflare R2");
        editor.AccessKeyId = "x";
        editor.SecretKey = "y";
        editor.SaveCommand.Execute(null);
        editor.ErrorMessage.ShouldNotBeNull().ShouldContain("Endpoint"); // the <account-id> placeholder

        editor.SelectedPreset = editor.Presets.Single(p => p.Name == "Wasabi");
        editor.Region = "eu-central-2";
        editor.Endpoint.ShouldBe("https://s3.eu-central-2.wasabisys.com");

        editor.Name = "local";
        editor.Endpoint = minio.Profile.Endpoint.ToString();
        editor.AccessKeyId = minio.Profile.AccessKeyId;
        editor.SecretKey = minio.SecretKey;
        editor.PathStyle = true;
        await editor.TestConnectionCommand.ExecuteAsync(null);
        editor.TestMessage.ShouldNotBeNull().ShouldStartWith("✔ Connected");
        editor.Buckets.ShouldContain(bucket);

        editor.ProbeBucket = bucket;
        await editor.ProbeCommand.ExecuteAsync(null);
        editor.ProbeResults.Single(r => r.Name == "ObjectAcl").Status.ShouldBe(CapabilityStatus.Unsupported);

        editor.SaveCommand.Execute(null);
        editor.Result.ShouldBeTrue();
        _app.Secrets.Get("local").ShouldBe(minio.SecretKey);
        File.ReadAllText(Path.Combine(_app.Directory, "profiles.json")).ShouldNotContain(minio.SecretKey);
        _app.Services.Capabilities.Find("local", bucket).ShouldNotBeNull();
    }

    [Fact]
    public void Renaming_a_profile_moves_its_secret()
    {
        var profile = _app.AddProfile(new ConnectionProfile("old", new Uri("http://localhost:9000"), "k"), "s");
        var editor = new ProfileEditorViewModel(_app.Services, profile) { Name = "new" };

        editor.SaveCommand.Execute(null);

        _app.Services.Profiles.Load().Select(p => p.Name).ShouldBe(["new"]);
        _app.Secrets.Get("new").ShouldBe("s");
        _app.Secrets.Get("old").ShouldBeNull();
    }

    [Fact]
    public void Import_adds_selected_profiles_and_flags_existing_ones()
    {
        _app.AddProfile(new ConnectionProfile("aws-default", new Uri("https://s3.us-east-1.amazonaws.com"), "old"), "old");
        var found = new List<ImportedProfile>
        {
            new(new ConnectionProfile("aws-default", new Uri("https://s3.us-east-1.amazonaws.com"), "A1"), "S1", "AWS CLI"),
            new(new ConnectionProfile("rclone-minio", new Uri("http://localhost:9000"), "A2"), "S2", "rclone"),
        };
        var import = new ImportProfilesViewModel(_app.Services, found);

        import.Candidates[0].Exists.ShouldBeTrue();
        import.Candidates[0].IsSelected.ShouldBeFalse();
        import.ImportCommand.Execute(null);

        import.Imported.ShouldBe(1);
        _app.Secrets.Get("rclone-minio").ShouldBe("S2");
        _app.Services.Profiles.Find("aws-default")!.AccessKeyId.ShouldBe("old");
    }

    public void Dispose() => _app.Dispose();
}
