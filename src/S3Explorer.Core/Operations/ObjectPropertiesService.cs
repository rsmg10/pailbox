using Amazon.S3;
using Amazon.S3.Model;
using S3Explorer.Core.Capabilities;

namespace S3Explorer.Core.Operations;

public sealed record ObjectProperties(
    string Bucket,
    string Key,
    long Size,
    DateTime? LastModified,
    string? ETag,
    string? ContentType,
    string? CacheControl,
    string? ContentDisposition,
    string? ContentEncoding,
    string? StorageClass,
    string? VersionId,
    string? ServerSideEncryption,
    IReadOnlyDictionary<string, string> Metadata);

/// <summary>New headers for an object. Custom metadata keys are given without the x-amz-meta- prefix.</summary>
public sealed record MetadataUpdate(
    string? ContentType,
    string? CacheControl,
    string? ContentDisposition,
    string? ContentEncoding,
    IReadOnlyDictionary<string, string> Metadata,
    string? StorageClass = null);

public sealed class ObjectPropertiesService(IAmazonS3 client)
{
    private const string MetaPrefix = "x-amz-meta-";

    public async Task<ObjectProperties> GetAsync(string bucket, string key, string? versionId = null, CancellationToken ct = default)
    {
        var head = await client.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = key, VersionId = versionId }, ct);
        var metadata = head.Metadata.Keys.ToDictionary(
            k => k.StartsWith(MetaPrefix, StringComparison.OrdinalIgnoreCase) ? k[MetaPrefix.Length..] : k,
            k => head.Metadata[k]);
        return new ObjectProperties(bucket, key, head.ContentLength, head.LastModified, head.ETag, head.Headers.ContentType,
            head.Headers.CacheControl, head.Headers.ContentDisposition, head.Headers.ContentEncoding,
            head.StorageClass?.Value is { Length: > 0 } storageClass ? storageClass : "STANDARD",
            head.VersionId is { Length: > 0 } and not "null" ? head.VersionId : null,
            head.ServerSideEncryptionMethod?.Value is { Length: > 0 } sse ? sse : null, metadata);
    }

    /// <summary>S3 can't edit headers in place; the object is copied onto itself with the new ones.</summary>
    public Task UpdateMetadataAsync(string bucket, string key, MetadataUpdate update, CancellationToken ct = default) =>
        FeatureNotSupportedException.Guard(Capability.MetadataReplace, () =>
            new ObjectOperations(client).CopyObjectAsync(bucket, key, bucket, key, ct, request =>
            {
                request.MetadataDirective = S3MetadataDirective.REPLACE;
                request.ContentType = update.ContentType;
                request.Headers.CacheControl = update.CacheControl;
                request.Headers.ContentDisposition = update.ContentDisposition;
                request.Headers.ContentEncoding = update.ContentEncoding;
                request.Metadata.Clear();
                foreach (var (name, value) in update.Metadata) request.Metadata.Add(MetaPrefix + name, value);
                if (update.StorageClass is { Length: > 0 } storageClass) request.StorageClass = S3StorageClass.FindValue(storageClass);
            }));

    public async Task<IReadOnlyDictionary<string, string>> GetTagsAsync(string bucket, string key, CancellationToken ct = default)
    {
        var response = await FeatureNotSupportedException.Guard(Capability.ObjectTagging, () =>
            client.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = key }, ct));
        return (response.Tagging ?? []).ToDictionary(t => t.Key, t => t.Value);
    }

    public Task SetTagsAsync(string bucket, string key, IReadOnlyDictionary<string, string> tags, CancellationToken ct = default) =>
        FeatureNotSupportedException.Guard(Capability.ObjectTagging, () => tags.Count == 0
            ? client.DeleteObjectTaggingAsync(new DeleteObjectTaggingRequest { BucketName = bucket, Key = key }, ct)
            : client.PutObjectTaggingAsync(new PutObjectTaggingRequest
            {
                BucketName = bucket, Key = key,
                Tagging = new Tagging { TagSet = tags.Select(t => new Tag { Key = t.Key, Value = t.Value }).ToList() },
            }, ct));
}
