using S3Explorer.Core.Buckets;
using Shouldly;

namespace S3Explorer.Tests.Integration;

[Collection(MinioCollection.Name)]
public class BucketSettingsTests(MinioFixture minio)
{
    private BucketSettingsService Settings => new(minio.Client);

    [Fact]
    public async Task Create_and_delete_a_bucket()
    {
        var name = $"new-{Guid.NewGuid():N}"[..20];

        await Settings.CreateBucketAsync(name);
        (await minio.Client.ListBucketsAsync()).Buckets!.Select(b => b.BucketName).ShouldContain(name);

        await Settings.DeleteBucketAsync(name);
        (await minio.Client.ListBucketsAsync()).Buckets?.Select(b => b.BucketName).ShouldNotContain(name);
    }

    [Fact]
    public async Task Force_delete_empties_a_versioned_bucket_first()
    {
        var bucket = await minio.CreateVersionedBucketAsync();
        await minio.PutAsync(bucket, "a.txt", "1");
        await minio.PutAsync(bucket, "a.txt", "2");
        await minio.Client.DeleteObjectAsync(bucket, "a.txt"); // leaves a delete marker + 2 versions

        await Should.ThrowAsync<Amazon.S3.AmazonS3Exception>(() => Settings.DeleteBucketAsync(bucket));
        await Settings.DeleteBucketAsync(bucket, force: true);

        (await minio.Client.ListBucketsAsync()).Buckets?.Select(b => b.BucketName).ShouldNotContain(bucket);
    }

    [Fact]
    public async Task Versioning_can_be_enabled_and_suspended()
    {
        var bucket = await minio.CreateBucketAsync();

        (await Settings.GetVersioningAsync(bucket)).ShouldBe(VersioningState.Off);
        await Settings.SetVersioningAsync(bucket, enabled: true);
        (await Settings.GetVersioningAsync(bucket)).ShouldBe(VersioningState.Enabled);
        await Settings.SetVersioningAsync(bucket, enabled: false);
        (await Settings.GetVersioningAsync(bucket)).ShouldBe(VersioningState.Suspended);
    }

    [Fact]
    public async Task Policy_put_read_and_delete()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.PutAsync(bucket, "public/a.txt", "hi");

        await Settings.PutPolicyAsync(bucket, PolicyTemplates.PublicRead(bucket, "public/"));

        (await Settings.GetPolicyAsync(bucket)).ShouldNotBeNull().ShouldContain("public/*");
        using var http = new HttpClient();
        (await http.GetAsync(new Uri(minio.Profile.Endpoint, $"{bucket}/public/a.txt"))).IsSuccessStatusCode.ShouldBeTrue();

        await Settings.DeletePolicyAsync(bucket);
        (await Settings.GetPolicyAsync(bucket)).ShouldBeNull();
    }

    [Fact]
    public async Task Invalid_policy_json_is_rejected_before_reaching_the_server()
    {
        var bucket = await minio.CreateBucketAsync();

        await Should.ThrowAsync<ArgumentException>(() => Settings.PutPolicyAsync(bucket, "{ nope"));
    }

    [Fact]
    public async Task Lifecycle_rules_round_trip()
    {
        var bucket = await minio.CreateBucketAsync();
        var rules = new List<LifecycleRuleModel>
        {
            new("expire-tmp", "tmp/", Enabled: true, ExpirationDays: 7, NoncurrentVersionExpirationDays: null, AbortIncompleteMultipartUploadDays: null),
            new("clean-logs", "logs/", Enabled: false, ExpirationDays: 30, NoncurrentVersionExpirationDays: 10, AbortIncompleteMultipartUploadDays: null),
        };

        (await Settings.GetLifecycleAsync(bucket)).ShouldBeEmpty();
        await Settings.PutLifecycleAsync(bucket, rules);
        (await Settings.GetLifecycleAsync(bucket)).OrderBy(r => r.Id).ShouldBe(rules.OrderBy(r => r.Id));

        await Settings.PutLifecycleAsync(bucket, []);
        (await Settings.GetLifecycleAsync(bucket)).ShouldBeEmpty();
    }
}

[Collection(MinioCollection.Name)]
public class LifecycleAdvancedRuleTests(MinioFixture minio)
{
    [Fact]
    public async Task Rules_the_editor_cannot_represent_are_flagged_and_kept_verbatim_on_save()
    {
        var bucket = await minio.CreateBucketAsync();
        await minio.Client.PutLifecycleConfigurationAsync(new Amazon.S3.Model.PutLifecycleConfigurationRequest
        {
            BucketName = bucket,
            Configuration = new Amazon.S3.Model.LifecycleConfiguration
            {
                Rules =
                [
                    new Amazon.S3.Model.LifecycleRule
                    {
                        Id = "by-tag",
                        Status = Amazon.S3.LifecycleRuleStatus.Enabled,
                        Filter = new Amazon.S3.Model.LifecycleFilter
                        {
                            LifecycleFilterPredicate = new Amazon.S3.Model.LifecycleTagPredicate { Tag = new Amazon.S3.Model.Tag { Key = "temp", Value = "yes" } },
                        },
                        Expiration = new Amazon.S3.Model.LifecycleRuleExpiration { Days = 3 },
                    },
                ],
            },
        });
        var settings = new BucketSettingsService(minio.Client);

        var rules = await settings.GetLifecycleAsync(bucket);
        rules.ShouldHaveSingleItem().HasAdvancedSettings.ShouldBeTrue();

        await settings.PutLifecycleAsync(bucket, [.. rules, new LifecycleRuleModel("tmp", "tmp/", true, 1, null, null)]);

        var raw = await minio.Client.GetLifecycleConfigurationAsync(new Amazon.S3.Model.GetLifecycleConfigurationRequest { BucketName = bucket });
        var kept = raw.Configuration.Rules.Single(r => r.Id == "by-tag");
        (kept.Filter.LifecycleFilterPredicate as Amazon.S3.Model.LifecycleTagPredicate)!.Tag.Key.ShouldBe("temp");
        raw.Configuration.Rules.Select(r => r.Id).ShouldBe(["by-tag", "tmp"], ignoreOrder: true);
    }
}
