using Amazon.S3;
using Amazon.S3.Model;
using S3Explorer.Core.Permissions;
using Shouldly;

namespace S3Explorer.Tests.Unit;

public class AclMappingTests
{
    [Fact]
    public void Grants_round_trip_through_the_model()
    {
        var grants = new List<S3Grant>
        {
            new() { Grantee = new S3Grantee { CanonicalUser = "owner-id", DisplayName = "me" }, Permission = S3Permission.FULL_CONTROL },
            new() { Grantee = new S3Grantee { URI = AclGrant.AllUsersUri }, Permission = S3Permission.READ },
        };

        var model = AclGrant.FromS3(grants);

        model.ShouldBe([
            new AclGrant(GranteeKind.User, "owner-id", "me", AclPermission.FullControl),
            new AclGrant(GranteeKind.Group, AclGrant.AllUsersUri, null, AclPermission.Read),
        ]);
        AclGrant.FromS3(model.Select(g => g.ToS3()).ToList()).ShouldBe(model);
    }

    [Fact]
    public void Public_read_is_detected()
    {
        new AclInfo("o", null, [new AclGrant(GranteeKind.Group, AclGrant.AllUsersUri, null, AclPermission.Read)]).IsPublicRead.ShouldBeTrue();
        new AclInfo("o", null, [new AclGrant(GranteeKind.User, "o", null, AclPermission.FullControl)]).IsPublicRead.ShouldBeFalse();
    }

    [Fact]
    public void Policy_json_is_validated_before_sending()
    {
        Should.Throw<ArgumentException>(() => S3Explorer.Core.Buckets.BucketPolicyExtensions.ValidatePolicyJson("{ not json"));
        Should.Throw<ArgumentException>(() => S3Explorer.Core.Buckets.BucketPolicyExtensions.ValidatePolicyJson("""{"Version":"2012-10-17"}"""));
        S3Explorer.Core.Buckets.BucketPolicyExtensions.ValidatePolicyJson("""{"Version":"2012-10-17","Statement":[]}""");
    }

    [Fact]
    public void Public_read_policy_template_targets_the_prefix()
    {
        var policy = S3Explorer.Core.Buckets.PolicyTemplates.PublicRead("media", "public/");

        policy.ShouldContain("\"arn:aws:s3:::media/public/*\"");
        policy.ShouldContain("s3:GetObject");
        S3Explorer.Core.Buckets.BucketPolicyExtensions.ValidatePolicyJson(policy);
    }
}
