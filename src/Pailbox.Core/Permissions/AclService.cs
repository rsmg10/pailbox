using Amazon.S3;
using Amazon.S3.Model;
using Pailbox.Core.Browsing;
using Pailbox.Core.Capabilities;

namespace Pailbox.Core.Permissions;

/// <summary>Object and bucket ACLs. Providers without ACL support throw <see cref="FeatureNotSupportedException"/>.</summary>
public sealed class AclService(IAmazonS3 client)
{
    public static readonly IReadOnlyList<S3CannedACL> CannedAcls =
    [
        S3CannedACL.Private, S3CannedACL.PublicRead, S3CannedACL.PublicReadWrite, S3CannedACL.AuthenticatedRead,
        S3CannedACL.BucketOwnerRead, S3CannedACL.BucketOwnerFullControl,
    ];

    /// <summary>Parses a canned ACL name such as <c>public-read</c> (case-insensitive) into one of <see cref="CannedAcls"/>.</summary>
    public static bool TryParseCanned(string name, out S3CannedACL? acl)
    {
        acl = CannedAcls.FirstOrDefault(a => string.Equals(a.Value, name, StringComparison.OrdinalIgnoreCase));
        return acl != null;
    }

    public async Task<AclInfo> GetObjectAclAsync(string bucket, string key, string? versionId = null, CancellationToken ct = default)
    {
        var response = await FeatureNotSupportedException.Guard(Capability.ObjectAcl, () =>
            client.GetObjectAclAsync(new GetObjectAclRequest { BucketName = bucket, Key = key, VersionId = versionId }, ct));
        return new AclInfo(response.Owner?.Id ?? "", response.Owner?.DisplayName, AclGrant.FromS3(response.Grants));
    }

    public Task SetObjectCannedAclAsync(string bucket, string key, S3CannedACL acl, CancellationToken ct = default) =>
        FeatureNotSupportedException.Guard(Capability.ObjectAcl, () =>
            client.PutObjectAclAsync(new PutObjectAclRequest { BucketName = bucket, Key = key, ACL = acl }, ct));

    public Task SetObjectAclAsync(string bucket, string key, AclInfo acl, CancellationToken ct = default) =>
        FeatureNotSupportedException.Guard(Capability.ObjectAcl, () =>
            client.PutObjectAclAsync(new PutObjectAclRequest
            {
                BucketName = bucket, Key = key, AccessControlPolicy = ToPolicy(acl),
            }, ct));

    /// <summary>Applies a canned ACL to every object under a folder. Returns how many objects changed.</summary>
    public Task<int> SetCannedAclRecursiveAsync(string bucket, string prefix, S3CannedACL acl, IProgress<int>? progress = null,
        CancellationToken ct = default) => SetCannedAclAsync(bucket, [prefix], acl, progress, ct);

    /// <summary>
    /// Applies a canned ACL to a selection: keys ending in <c>/</c> (and the empty key, the whole bucket) are folders and
    /// cover every object under them; anything else is a single object. Returns how many objects changed.
    /// </summary>
    public async Task<int> SetCannedAclAsync(string bucket, IEnumerable<string> keys, S3CannedACL acl, IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        var count = 0;
        foreach (var key in keys)
        {
            if (key == "" || key.EndsWith('/'))
            {
                await foreach (var entry in new ObjectBrowser(client).ListRecursiveAsync(bucket, key, ct))
                {
                    await SetObjectCannedAclAsync(bucket, entry.Key, acl, ct);
                    progress?.Report(count + 1);
                    count++;
                }
            }
            else
            {
                await SetObjectCannedAclAsync(bucket, key, acl, ct);
                progress?.Report(count + 1);
                count++;
            }
        }
        return count;
    }

    public async Task<AclInfo> GetBucketAclAsync(string bucket, CancellationToken ct = default)
    {
        var response = await FeatureNotSupportedException.Guard(Capability.BucketAcl, () =>
            client.GetBucketAclAsync(new GetBucketAclRequest { BucketName = bucket }, ct));
        return new AclInfo(response.Owner?.Id ?? "", response.Owner?.DisplayName, AclGrant.FromS3(response.Grants));
    }

    public Task SetBucketCannedAclAsync(string bucket, S3CannedACL acl, CancellationToken ct = default) =>
        FeatureNotSupportedException.Guard(Capability.BucketAcl, () =>
            client.PutBucketAclAsync(new PutBucketAclRequest { BucketName = bucket, ACL = acl }, ct));

    public Task SetBucketAclAsync(string bucket, AclInfo acl, CancellationToken ct = default) =>
        FeatureNotSupportedException.Guard(Capability.BucketAcl, () =>
            client.PutBucketAclAsync(new PutBucketAclRequest { BucketName = bucket, AccessControlPolicy = ToPolicy(acl) }, ct));

    private static S3AccessControlList ToPolicy(AclInfo acl) => new()
    {
        Owner = new Owner { Id = acl.OwnerId, DisplayName = acl.OwnerName },
        Grants = acl.Grants.Select(g => g.ToS3()).ToList(),
    };
}
