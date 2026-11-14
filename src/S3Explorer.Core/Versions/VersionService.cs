using Amazon.S3;
using Amazon.S3.Model;
using S3Explorer.Core.Capabilities;
using S3Explorer.Core.Operations;

namespace S3Explorer.Core.Versions;

public sealed record ObjectVersion(string Key, string VersionId, bool IsLatest, bool IsDeleteMarker, long Size, DateTime? LastModified);

public sealed class VersionService(IAmazonS3 client)
{
    /// <summary>All versions of one key, newest first.</summary>
    public async Task<IReadOnlyList<ObjectVersion>> ListAsync(string bucket, string key, CancellationToken ct = default) =>
        (await ListUnderAsync(bucket, key, ct)).Where(v => v.Key == key).OrderByDescending(v => v.LastModified).ThenByDescending(v => v.IsLatest).ToList();

    /// <summary>Makes an old version the current one by copying it on top (history is kept).</summary>
    public Task RestoreAsync(string bucket, string key, string versionId, CancellationToken ct = default) =>
        FeatureNotSupportedException.Guard(Capability.Versioning, () =>
            new ObjectOperations(client).CopyObjectAsync(bucket, key, bucket, key, ct, sourceVersionId: versionId));

    public Task DeletePermanentlyAsync(string bucket, string key, string versionId, CancellationToken ct = default) =>
        FeatureNotSupportedException.Guard(Capability.Versioning, () =>
            client.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = key, VersionId = versionId }, ct));

    /// <summary>Keys under the prefix whose current version is a delete marker — i.e. recoverable deletions.</summary>
    public async Task<IReadOnlyList<string>> ListDeletedAsync(string bucket, string prefix, CancellationToken ct = default) =>
        (await ListUnderAsync(bucket, prefix, ct)).Where(v => v.IsLatest && v.IsDeleteMarker).Select(v => v.Key).Order(StringComparer.Ordinal).ToList();

    /// <summary>Removes the delete marker so the previous version becomes current again.</summary>
    public async Task UndeleteAsync(string bucket, string key, CancellationToken ct = default)
    {
        var marker = (await ListAsync(bucket, key, ct)).FirstOrDefault(v => v.IsLatest && v.IsDeleteMarker)
            ?? throw new InvalidOperationException($"'{key}' isn't deleted.");
        await DeletePermanentlyAsync(bucket, key, marker.VersionId, ct);
    }

    private async Task<List<ObjectVersion>> ListUnderAsync(string bucket, string prefix, CancellationToken ct)
    {
        var all = new List<ObjectVersion>();
        string? keyMarker = null, versionMarker = null;
        do
        {
            var response = await FeatureNotSupportedException.Guard(Capability.Versioning, () =>
                client.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket, Prefix = prefix, KeyMarker = keyMarker, VersionIdMarker = versionMarker }, ct));
            all.AddRange((response.Versions ?? []).Select(v => new ObjectVersion(
                v.Key, v.VersionId ?? "null", v.IsLatest == true, v.IsDeleteMarker == true, v.Size ?? 0, v.LastModified)));
            (keyMarker, versionMarker) = response.IsTruncated == true ? (response.NextKeyMarker, response.NextVersionIdMarker) : (null, null);
        } while (keyMarker != null);
        return all;
    }
}
