using Amazon.S3;
using Pailbox.Core.Buckets;
using Pailbox.Core.Capabilities;
using Pailbox.Core.Permissions;
using Shouldly;

namespace Pailbox.Tests.Integration;

[Collection(LocalStackCollection.Name)]
public class AclAndCorsTests(LocalStackFixture localstack)
{
    [Fact]
    public async Task Canned_public_read_on_an_object_is_visible_as_an_everyone_grant()
    {
        var bucket = await localstack.CreateBucketAsync();
        await localstack.Client.PutObjectAsync(new Amazon.S3.Model.PutObjectRequest { BucketName = bucket, Key = "a.txt", ContentBody = "a" });
        var acls = new AclService(localstack.Client);

        await acls.SetObjectCannedAclAsync(bucket, "a.txt", S3CannedACL.PublicRead);

        var acl = await acls.GetObjectAclAsync(bucket, "a.txt");
        acl.IsPublicRead.ShouldBeTrue();
        acl.Grants.ShouldContain(g => g.Grantee == AclGrant.AllUsersUri && g.GranteeLabel == "Everyone (public)");
    }

    [Fact]
    public async Task Explicit_grants_can_be_edited_and_removed()
    {
        var bucket = await localstack.CreateBucketAsync();
        await localstack.Client.PutObjectAsync(new Amazon.S3.Model.PutObjectRequest { BucketName = bucket, Key = "a.txt", ContentBody = "a" });
        var acls = new AclService(localstack.Client);
        var current = await acls.GetObjectAclAsync(bucket, "a.txt");

        var withPublic = current with { Grants = [.. current.Grants, new AclGrant(GranteeKind.Group, AclGrant.AllUsersUri, null, AclPermission.Read)] };
        await acls.SetObjectAclAsync(bucket, "a.txt", withPublic);
        (await acls.GetObjectAclAsync(bucket, "a.txt")).IsPublicRead.ShouldBeTrue();

        await acls.SetObjectAclAsync(bucket, "a.txt", current);
        (await acls.GetObjectAclAsync(bucket, "a.txt")).IsPublicRead.ShouldBeFalse();
    }

    [Fact]
    public async Task Recursive_acl_change_covers_every_object_in_the_folder()
    {
        var bucket = await localstack.CreateBucketAsync();
        foreach (var key in new[] { "pub/a.txt", "pub/b/c.txt", "private.txt" })
            await localstack.Client.PutObjectAsync(new Amazon.S3.Model.PutObjectRequest { BucketName = bucket, Key = key, ContentBody = "x" });
        var acls = new AclService(localstack.Client);

        var changed = await acls.SetCannedAclRecursiveAsync(bucket, "pub/", S3CannedACL.PublicRead);

        changed.ShouldBe(2);
        (await acls.GetObjectAclAsync(bucket, "pub/b/c.txt")).IsPublicRead.ShouldBeTrue();
        (await acls.GetObjectAclAsync(bucket, "private.txt")).IsPublicRead.ShouldBeFalse();
    }

    [Fact]
    public async Task Acl_can_be_applied_to_a_mixed_selection_of_files_and_folders()
    {
        var bucket = await localstack.CreateBucketAsync();
        foreach (var key in new[] { "one.txt", "two.txt", "skip.txt", "pics/a.png", "pics/deep/b.png", "other/c.png" })
            await localstack.Client.PutObjectAsync(new Amazon.S3.Model.PutObjectRequest { BucketName = bucket, Key = key, ContentBody = "x" });
        var acls = new AclService(localstack.Client);
        var reported = new List<int>();

        var changed = await acls.SetCannedAclAsync(bucket, ["one.txt", "two.txt", "pics/"], S3CannedACL.PublicRead,
            new SyncProgress(reported.Add));

        changed.ShouldBe(4);
        reported.ShouldBe([1, 2, 3, 4]);
        foreach (var key in new[] { "one.txt", "two.txt", "pics/a.png", "pics/deep/b.png" })
            (await acls.GetObjectAclAsync(bucket, key)).IsPublicRead.ShouldBeTrue(key);
        foreach (var key in new[] { "skip.txt", "other/c.png" })
            (await acls.GetObjectAclAsync(bucket, key)).IsPublicRead.ShouldBeFalse(key);
    }

    private sealed class SyncProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }

    [Fact]
    public async Task Bucket_acl_can_be_changed()
    {
        var bucket = await localstack.CreateBucketAsync();
        var acls = new AclService(localstack.Client);

        await acls.SetBucketCannedAclAsync(bucket, S3CannedACL.PublicRead);

        (await acls.GetBucketAclAsync(bucket)).IsPublicRead.ShouldBeTrue();
    }

    [Fact]
    public async Task Cors_rules_round_trip_and_can_be_cleared()
    {
        var bucket = await localstack.CreateBucketAsync();
        var settings = new BucketSettingsService(localstack.Client);
        var rules = new List<CorsRuleModel>
        {
            new(["https://app.example.ly"], ["GET", "PUT"], ["*"], ["ETag"], 3000),
        };

        (await settings.GetCorsAsync(bucket)).ShouldBeEmpty();
        await settings.PutCorsAsync(bucket, rules);
        (await settings.GetCorsAsync(bucket)).ShouldBe(rules);

        await settings.PutCorsAsync(bucket, []);
        (await settings.GetCorsAsync(bucket)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Probe_reports_acls_as_supported_where_they_are()
    {
        var bucket = await localstack.CreateBucketAsync();

        var report = await new CapabilityProbe(localstack.Client).RunAsync(bucket);

        report[Capability.ObjectAcl].Status.ShouldBe(CapabilityStatus.Supported, report[Capability.ObjectAcl].Detail);
        report[Capability.Cors].Status.ShouldBe(CapabilityStatus.Supported, report[Capability.Cors].Detail);
    }
}
