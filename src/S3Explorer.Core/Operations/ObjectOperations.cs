using Amazon.S3;
using Amazon.S3.Model;
using S3Explorer.Core.Browsing;

namespace S3Explorer.Core.Operations;

public sealed class DestinationExistsException(string bucket, string key)
    : Exception($"'{key}' already exists in '{bucket}'.")
{
    public string Bucket { get; } = bucket;
    public string Key { get; } = key;
}

/// <summary>
/// Create / delete / copy / move / rename. Keys ending in '/' are folders and act recursively.
/// Copies are server-side; objects above <c>multipartCopyThreshold</c> (S3's single-copy limit is 5 GB)
/// are copied in parts.
/// </summary>
public sealed class ObjectOperations(IAmazonS3 client, long multipartCopyThreshold = 5L * 1024 * 1024 * 1024,
    long copyPartSize = 512L * 1024 * 1024)
{
    private const int DeleteBatchSize = 1000; // S3's DeleteObjects limit
    private readonly ObjectBrowser _browser = new(client);

    public async Task<string> CreateFolderAsync(string bucket, string parentPrefix, string name, CancellationToken ct = default)
    {
        S3Path.ValidateName(name);
        var key = S3Path.Folder(parentPrefix, name);
        await client.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key, ContentBody = "" }, ct);
        return key;
    }

    public async Task<bool> ExistsAsync(string bucket, string key, CancellationToken ct = default)
    {
        if (S3Path.IsFolder(key))
        {
            var listing = await client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Prefix = key, MaxKeys = 1 }, ct);
            return listing.KeyCount > 0;
        }
        try
        {
            await client.GetObjectMetadataAsync(bucket, key, ct);
            return true;
        }
        catch (AmazonS3Exception e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    /// <summary>Deletes objects, and everything under any folder keys. Returns how many objects were deleted.</summary>
    public async Task<int> DeleteAsync(string bucket, IEnumerable<string> keys, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        var all = new List<string>();
        foreach (var key in keys)
        {
            // "" is the bucket root: everything in it.
            if (key.Length > 0 && !S3Path.IsFolder(key)) { all.Add(key); continue; }
            await foreach (var entry in _browser.ListRecursiveAsync(bucket, key, ct)) all.Add(entry.Key);
        }

        var deleted = 0;
        foreach (var batch in all.Distinct().Chunk(DeleteBatchSize))
        {
            try
            {
                await client.DeleteObjectsAsync(new DeleteObjectsRequest
                {
                    BucketName = bucket, Objects = batch.Select(k => new KeyVersion { Key = k }).ToList(), Quiet = true,
                }, ct);
            }
            catch (DeleteObjectsException e) when (e.Response?.DeleteErrors is { Count: > 0 } errors)
            {
                throw new InvalidOperationException(
                    $"{errors.Count} object(s) couldn't be deleted, e.g. '{errors[0].Key}': {errors[0].Code} {errors[0].Message}", e);
            }
            deleted += batch.Length;
            progress?.Report(deleted);
        }
        return deleted;
    }

    /// <summary>
    /// Copies an object to <paramref name="destinationKey"/>, or a folder (key ending '/') to the
    /// destination folder. Returns the number of objects copied.
    /// </summary>
    public async Task<int> CopyAsync(string sourceBucket, string sourceKey, string destinationBucket, string destinationKey,
        bool overwrite = false, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        if (!S3Path.IsFolder(sourceKey))
        {
            if (S3Path.IsFolder(destinationKey)) destinationKey += S3Path.Name(sourceKey);
            if (sourceBucket == destinationBucket && sourceKey == destinationKey) throw new InvalidOperationException("Source and destination are the same.");
            if (!overwrite && await ExistsAsync(destinationBucket, destinationKey, ct)) throw new DestinationExistsException(destinationBucket, destinationKey);
            await CopyObjectAsync(sourceBucket, sourceKey, destinationBucket, destinationKey, ct);
            progress?.Report(1);
            return 1;
        }

        destinationKey = S3Path.NormalizeFolder(destinationKey);
        if (sourceBucket == destinationBucket && destinationKey.StartsWith(sourceKey, StringComparison.Ordinal))
            throw new InvalidOperationException("Can't copy a folder into itself.");
        if (!overwrite && await ExistsAsync(destinationBucket, destinationKey, ct)) throw new DestinationExistsException(destinationBucket, destinationKey);

        var copied = 0;
        await foreach (var entry in _browser.ListRecursiveAsync(sourceBucket, sourceKey, ct))
        {
            await CopyObjectAsync(sourceBucket, entry.Key, destinationBucket, destinationKey + S3Path.Relative(sourceKey, entry.Key), ct);
            copied++;
            progress?.Report(copied);
        }
        return copied;
    }

    public async Task<int> MoveAsync(string sourceBucket, string sourceKey, string destinationBucket, string destinationKey,
        bool overwrite = false, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        var count = await CopyAsync(sourceBucket, sourceKey, destinationBucket, destinationKey, overwrite, progress, ct);
        await DeleteAsync(sourceBucket, [sourceKey], ct: ct);
        return count;
    }

    /// <summary>Renames within the same folder. Returns the new key.</summary>
    public async Task<string> RenameAsync(string bucket, string key, string newName, CancellationToken ct = default)
    {
        S3Path.ValidateName(newName);
        var parent = S3Path.Parent(key);
        var newKey = S3Path.IsFolder(key) ? S3Path.Folder(parent, newName) : parent + newName;
        if (newKey == key) return key;
        await MoveAsync(bucket, key, bucket, newKey, ct: ct);
        return newKey;
    }

    internal async Task CopyObjectAsync(string sourceBucket, string sourceKey, string destinationBucket, string destinationKey,
        CancellationToken ct, Action<CopyObjectRequest>? customize = null, string? sourceVersionId = null)
    {
        var head = await client.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = sourceBucket, Key = sourceKey, VersionId = sourceVersionId }, ct);
        if (head.ContentLength <= multipartCopyThreshold)
        {
            var request = new CopyObjectRequest
            {
                SourceBucket = sourceBucket, SourceKey = sourceKey, SourceVersionId = sourceVersionId,
                DestinationBucket = destinationBucket, DestinationKey = destinationKey,
            };
            customize?.Invoke(request);
            await client.CopyObjectAsync(request, ct);
            return;
        }

        // CopyObject is limited to 5 GB; bigger objects are copied part by part, and the
        // metadata has to be carried over by hand because a new upload starts empty.
        var probe = new CopyObjectRequest { MetadataDirective = S3MetadataDirective.REPLACE, ContentType = head.Headers.ContentType };
        CopyHeaders(head, probe.Headers, probe.Metadata);
        customize?.Invoke(probe);

        var initiate = new InitiateMultipartUploadRequest { BucketName = destinationBucket, Key = destinationKey, ContentType = probe.ContentType };
        CopyHeaders(probe.Headers, probe.Metadata, initiate.Headers, initiate.Metadata);
        var upload = await client.InitiateMultipartUploadAsync(initiate, ct);
        try
        {
            var parts = new List<PartETag>();
            var partNumber = 1;
            for (long offset = 0; offset < head.ContentLength; offset += copyPartSize, partNumber++)
            {
                var part = await client.CopyPartAsync(new CopyPartRequest
                {
                    SourceBucket = sourceBucket, SourceKey = sourceKey, SourceVersionId = sourceVersionId,
                    DestinationBucket = destinationBucket, DestinationKey = destinationKey,
                    UploadId = upload.UploadId, PartNumber = partNumber,
                    FirstByte = offset, LastByte = Math.Min(offset + copyPartSize, head.ContentLength) - 1,
                }, ct);
                parts.Add(new PartETag { PartNumber = partNumber, ETag = part.ETag });
            }
            await client.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest
            {
                BucketName = destinationBucket, Key = destinationKey, UploadId = upload.UploadId, PartETags = parts,
            }, ct);
        }
        catch
        {
            await client.AbortMultipartUploadAsync(destinationBucket, destinationKey, upload.UploadId, CancellationToken.None);
            throw;
        }
    }

    private static void CopyHeaders(GetObjectMetadataResponse head, HeadersCollection headers, MetadataCollection metadata)
    {
        headers.CacheControl = head.Headers.CacheControl;
        headers.ContentDisposition = head.Headers.ContentDisposition;
        headers.ContentEncoding = head.Headers.ContentEncoding;
        foreach (var key in head.Metadata.Keys) metadata.Add(key, head.Metadata[key]);
    }

    private static void CopyHeaders(HeadersCollection fromHeaders, MetadataCollection fromMetadata, HeadersCollection headers, MetadataCollection metadata)
    {
        headers.CacheControl = fromHeaders.CacheControl;
        headers.ContentDisposition = fromHeaders.ContentDisposition;
        headers.ContentEncoding = fromHeaders.ContentEncoding;
        foreach (var key in fromMetadata.Keys) metadata.Add(key, fromMetadata[key]);
    }
}
