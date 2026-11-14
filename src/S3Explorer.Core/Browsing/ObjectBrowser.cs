using System.Runtime.CompilerServices;
using Amazon.S3;
using Amazon.S3.Model;

namespace S3Explorer.Core.Browsing;

public sealed record BucketInfo(string Name, DateTime? CreationDate);

public sealed record S3Entry(string Bucket, string Key, bool IsFolder, long Size, DateTime? LastModified, string? ETag, string? StorageClass)
{
    public string Name => S3Path.Name(Key);
}

public sealed record ListingPage(IReadOnlyList<S3Entry> Entries, string? NextToken)
{
    public bool HasMore => NextToken != null;
}

public sealed class ObjectBrowser(IAmazonS3 client)
{
    public async Task<IReadOnlyList<BucketInfo>> ListBucketsAsync(CancellationToken ct = default)
    {
        var response = await client.ListBucketsAsync(ct);
        return (response.Buckets ?? []).Select(b => new BucketInfo(b.BucketName, b.CreationDate)).OrderBy(b => b.Name).ToList();
    }

    /// <summary>One level of a "folder": sub-folders first, then files, each sorted by name.</summary>
    public async Task<ListingPage> ListAsync(string bucket, string prefix, string? continuationToken = null, int pageSize = 1000,
        CancellationToken ct = default)
    {
        prefix = S3Path.NormalizeFolder(prefix);
        var response = await client.ListObjectsV2Async(new ListObjectsV2Request
        {
            BucketName = bucket, Prefix = prefix, Delimiter = "/", MaxKeys = pageSize, ContinuationToken = continuationToken,
        }, ct);

        var folders = (response.CommonPrefixes ?? [])
            .Select(p => new S3Entry(bucket, p, IsFolder: true, 0, null, null, null));
        var files = (response.S3Objects ?? [])
            .Where(o => o.Key != prefix) // the folder's own placeholder object
            .Select(o => ToEntry(bucket, o));
        var entries = folders.OrderBy(e => e.Key, StringComparer.Ordinal)
            .Concat(files.OrderBy(e => e.Key, StringComparer.Ordinal))
            .ToList();

        return new ListingPage(entries, response.IsTruncated == true ? response.NextContinuationToken : null);
    }

    /// <summary>Every object under the prefix, at any depth (including folder placeholders).</summary>
    public async IAsyncEnumerable<S3Entry> ListRecursiveAsync(string bucket, string prefix, [EnumeratorCancellation] CancellationToken ct = default)
    {
        string? token = null;
        do
        {
            var response = await client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Prefix = prefix, ContinuationToken = token }, ct);
            foreach (var o in response.S3Objects ?? []) yield return ToEntry(bucket, o);
            token = response.IsTruncated == true ? response.NextContinuationToken : null;
        } while (token != null);
    }

    public async Task<IReadOnlyList<S3Entry>> SearchAsync(string bucket, string prefix, string term, int limit = 500, CancellationToken ct = default)
    {
        var results = new List<S3Entry>();
        await foreach (var entry in ListRecursiveAsync(bucket, S3Path.NormalizeFolder(prefix), ct))
        {
            if (!entry.Name.Contains(term, StringComparison.OrdinalIgnoreCase)) continue;
            results.Add(entry);
            if (results.Count >= limit) break;
        }
        return results;
    }

    private static S3Entry ToEntry(string bucket, S3Object o) =>
        new(bucket, o.Key, S3Path.IsFolder(o.Key), o.Size ?? 0, o.LastModified, o.ETag, o.StorageClass?.Value);
}
