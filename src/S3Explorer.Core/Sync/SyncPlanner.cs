using Amazon.S3;
using S3Explorer.Core.Browsing;
using S3Explorer.Core.Transfers;

namespace S3Explorer.Core.Sync;

public enum SyncDirection
{
    /// <summary>Make the remote prefix match the local directory.</summary>
    Upload,

    /// <summary>Make the local directory match the remote prefix.</summary>
    Download,
}

public enum CompareMode
{
    /// <summary>Different size, or the source is newer.</summary>
    SizeAndTime,
    SizeOnly,

    /// <summary>Different size or MD5 (falls back to size+time for multipart ETags).</summary>
    Checksum,
}

public sealed record SyncRequest(
    string LocalDirectory,
    string Bucket,
    string Prefix,
    SyncDirection Direction,
    bool DeleteExtraneous = false,
    CompareMode Compare = CompareMode.SizeAndTime);

public enum SyncActionKind { Upload, Download, DeleteRemote, DeleteLocal }

public sealed record SyncAction(SyncActionKind Kind, string RelativePath, string Reason, long Size);

public sealed record SyncPlan(SyncRequest Request, IReadOnlyList<SyncAction> Actions)
{
    public long BytesToTransfer => Actions.Where(a => a.Kind is SyncActionKind.Upload or SyncActionKind.Download).Sum(a => a.Size);
}

/// <summary>Works out what a sync would do without changing anything (the dry run).</summary>
public sealed class SyncPlanner(IAmazonS3 client)
{
    /// <summary>Filesystems and S3 round timestamps differently.</summary>
    private static readonly TimeSpan TimeTolerance = TimeSpan.FromSeconds(2);

    public async Task<SyncPlan> PlanAsync(SyncRequest request, CancellationToken ct = default)
    {
        var prefix = S3Path.NormalizeFolder(request.Prefix);
        var local = Directory.Exists(request.LocalDirectory)
            ? Directory.EnumerateFiles(request.LocalDirectory, "*", SearchOption.AllDirectories)
                .Where(f => !f.EndsWith(".s3x-part", StringComparison.Ordinal))
                .ToDictionary(f => Path.GetRelativePath(request.LocalDirectory, f).Replace(Path.DirectorySeparatorChar, '/'), f => new FileInfo(f))
            : [];
        var remote = new Dictionary<string, S3Entry>();
        await foreach (var entry in new ObjectBrowser(client).ListRecursiveAsync(request.Bucket, prefix, ct))
            if (!entry.IsFolder) remote[S3Path.Relative(prefix, entry.Key)] = entry;

        var actions = new List<SyncAction>();
        if (request.Direction == SyncDirection.Upload)
        {
            foreach (var (path, file) in local)
            {
                var reason = remote.TryGetValue(path, out var r) ? await DifferenceAsync(file, r, request.Compare, sourceIsLocal: true, ct) : "new";
                if (reason != null) actions.Add(new SyncAction(SyncActionKind.Upload, path, reason, file.Length));
            }
            if (request.DeleteExtraneous)
                actions.AddRange(remote.Where(r => !local.ContainsKey(r.Key)).Select(r => new SyncAction(SyncActionKind.DeleteRemote, r.Key, "not in local folder", r.Value.Size)));
        }
        else
        {
            foreach (var (path, entry) in remote)
            {
                var reason = local.TryGetValue(path, out var f) ? await DifferenceAsync(f, entry, request.Compare, sourceIsLocal: false, ct) : "new";
                if (reason != null) actions.Add(new SyncAction(SyncActionKind.Download, path, reason, entry.Size));
            }
            if (request.DeleteExtraneous)
                actions.AddRange(local.Where(l => !remote.ContainsKey(l.Key)).Select(l => new SyncAction(SyncActionKind.DeleteLocal, l.Key, "not in bucket", l.Value.Length)));
        }

        return new SyncPlan(request, actions.OrderBy(a => a.RelativePath, StringComparer.Ordinal).ToList());
    }

    private static async Task<string?> DifferenceAsync(FileInfo local, S3Entry remote, CompareMode mode, bool sourceIsLocal, CancellationToken ct)
    {
        if (local.Length != remote.Size) return "size differs";
        if (mode == CompareMode.SizeOnly) return null;

        var etag = remote.ETag?.Trim('"');
        if (mode == CompareMode.Checksum && etag is { Length: 32 } && !etag.Contains('-'))
            return await TransferQueue.IsSameAsync(local, remote.Size, remote.ETag, ct) ? null : "content differs";

        var localTime = local.LastWriteTimeUtc;
        var remoteTime = remote.LastModified?.ToUniversalTime() ?? DateTime.MinValue;
        return sourceIsLocal
            ? localTime > remoteTime + TimeTolerance ? "local is newer" : null
            : remoteTime > localTime + TimeTolerance ? "remote is newer" : null;
    }
}
