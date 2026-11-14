using System.Net;
using System.Security.Cryptography;
using Amazon.S3;
using Amazon.S3.Model;
using S3Explorer.Core.Browsing;

namespace S3Explorer.Core.Transfers;

/// <summary>
/// Runs uploads and downloads in the background, at most <see cref="TransferOptions.MaxParallel"/> at a time.
/// Failures land on the item (<see cref="TransferItem.Error"/>), never as exceptions. Events fire on worker threads.
/// Pause stops a transfer and Resume restarts it from the beginning (S3 offers no cheap byte-level resume
/// for downloads, and restarting uploads keeps no orphaned parts behind).
/// </summary>
public sealed class TransferQueue
{
    private const string PartialSuffix = ".s3x-part";
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(100);

    private readonly IAmazonS3 _client;
    private readonly TransferOptions _options;
    private readonly SemaphoreSlim _slots;
    private readonly List<TransferItem> _items = [];
    private readonly List<Task> _running = [];
    private readonly object _lock = new();

    public TransferQueue(IAmazonS3 client, TransferOptions? options = null)
    {
        _client = client;
        _options = options ?? new TransferOptions();
        if (_options.PartSize < 5 * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(options), "PartSize must be at least 5 MB.");
        _slots = new SemaphoreSlim(Math.Max(1, _options.MaxParallel));
    }

    public event Action<TransferItem>? ItemAdded;
    public event Action<TransferItem>? ItemUpdated;
    public event Action<TransferItem>? ItemRemoved;

    public BandwidthLimiter Limiter => _options.Limiter;

    public IReadOnlyList<TransferItem> Items
    {
        get { lock (_lock) return _items.ToList(); }
    }

    public TransferItem EnqueueUpload(string localPath, string bucket, string key, ConflictPolicy conflict = ConflictPolicy.Overwrite) =>
        Add(new TransferItem(TransferDirection.Upload, Path.GetFullPath(localPath), bucket, key, conflict, null));

    /// <summary>Uploads a directory as <c>prefix + directoryName/...</c>, keeping its structure.</summary>
    public IReadOnlyList<TransferItem> EnqueueUploadDirectory(string directory, string bucket, string prefix, ConflictPolicy conflict = ConflictPolicy.Overwrite)
    {
        directory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        var root = S3Path.NormalizeFolder(prefix) + Path.GetFileName(directory) + "/";
        return Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Select(file => EnqueueUpload(file, bucket, root + Path.GetRelativePath(directory, file).Replace(Path.DirectorySeparatorChar, '/'), conflict))
            .ToList();
    }

    public TransferItem EnqueueDownload(string bucket, string key, string localPath, ConflictPolicy conflict = ConflictPolicy.Overwrite, string? versionId = null) =>
        Add(new TransferItem(TransferDirection.Download, Path.GetFullPath(localPath), bucket, key, conflict, versionId));

    /// <summary>Downloads everything under a folder into <c>localDirectory/folderName/...</c> (or straight into it for the bucket root).</summary>
    public async Task<IReadOnlyList<TransferItem>> EnqueueDownloadPrefixAsync(string bucket, string prefix, string localDirectory,
        ConflictPolicy conflict = ConflictPolicy.Overwrite, CancellationToken ct = default)
    {
        prefix = S3Path.NormalizeFolder(prefix);
        var root = prefix.Length == 0 ? localDirectory : Path.Combine(localDirectory, S3Path.Name(prefix));
        var items = new List<TransferItem>();
        await foreach (var entry in new ObjectBrowser(_client).ListRecursiveAsync(bucket, prefix, ct))
        {
            if (entry.IsFolder) continue;
            var relative = S3Path.Relative(prefix, entry.Key).Replace('/', Path.DirectorySeparatorChar);
            items.Add(EnqueueDownload(bucket, entry.Key, Path.Combine(root, relative), conflict));
        }
        return items;
    }

    public void Cancel(TransferItem item)
    {
        if (item.State == TransferState.Queued || item.State == TransferState.Paused) Finish(item, TransferState.Cancelled);
        item.Cancellation?.Cancel();
    }

    public void Pause(TransferItem item)
    {
        if (item.State is not (TransferState.Queued or TransferState.Running)) return;
        item.PauseRequested = true;
        if (item.State == TransferState.Queued) Finish(item, TransferState.Paused);
        item.Cancellation?.Cancel();
    }

    public void Resume(TransferItem item)
    {
        if (item.State == TransferState.Paused) Restart(item);
    }

    public void Retry(TransferItem item)
    {
        if (item.State is TransferState.Failed or TransferState.Cancelled) Restart(item);
    }

    public void CancelAll()
    {
        foreach (var item in Items.Where(i => !i.IsFinished)) Cancel(item);
    }

    /// <summary>Removes finished items from the list.</summary>
    public void ClearFinished()
    {
        List<TransferItem> removed;
        lock (_lock)
        {
            removed = _items.Where(i => i.IsFinished && i.State != TransferState.Paused).ToList();
            _items.RemoveAll(removed.Contains);
        }
        foreach (var item in removed) ItemRemoved?.Invoke(item);
    }

    /// <summary>Completes when nothing is queued or running (including transfers retried meanwhile).</summary>
    public async Task WhenIdleAsync()
    {
        while (true)
        {
            Task[] running;
            lock (_lock) running = _running.ToArray();
            if (running.Length == 0) return;
            await Task.WhenAll(running);
            lock (_lock) _running.RemoveAll(t => t.IsCompleted);
        }
    }

    private TransferItem Add(TransferItem item)
    {
        lock (_lock) _items.Add(item);
        ItemAdded?.Invoke(item);
        Start(item);
        return item;
    }

    private void Restart(TransferItem item)
    {
        item.State = TransferState.Queued;
        item.Error = null;
        item.TransferredBytes = 0;
        item.PauseRequested = false;
        item.FinishedAt = null;
        ItemUpdated?.Invoke(item);
        Start(item);
    }

    private void Start(TransferItem item)
    {
        var cts = new CancellationTokenSource();
        item.Cancellation = cts;
        var task = Task.Run(() => RunAsync(item, cts.Token));
        lock (_lock) _running.Add(task);
    }

    private async Task RunAsync(TransferItem item, CancellationToken ct)
    {
        try
        {
            await _slots.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return; // cancelled or paused while queued; state already set
        }

        try
        {
            if (item.State != TransferState.Queued) return;
            item.State = TransferState.Running;
            item.StartedAt = DateTimeOffset.UtcNow;
            ItemUpdated?.Invoke(item);

            var skipped = item.Direction == TransferDirection.Upload ? await UploadAsync(item, ct) : await DownloadAsync(item, ct);
            Finish(item, skipped ? TransferState.Skipped : TransferState.Completed);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Finish(item, item.PauseRequested ? TransferState.Paused : TransferState.Cancelled);
        }
        catch (Exception e)
        {
            item.Error = e is AmazonS3Exception s3 ? $"{s3.ErrorCode ?? ((int)s3.StatusCode).ToString()}: {s3.Message}" : e.Message;
            Finish(item, TransferState.Failed);
        }
        finally
        {
            _slots.Release();
        }
    }

    private void Finish(TransferItem item, TransferState state)
    {
        item.State = state;
        item.FinishedAt = DateTimeOffset.UtcNow;
        if (state == TransferState.Completed) item.TransferredBytes = item.TotalBytes;
        ItemUpdated?.Invoke(item);
    }

    // ---------- uploads ----------

    private async Task<bool> UploadAsync(TransferItem item, CancellationToken ct)
    {
        var file = new FileInfo(item.LocalPath);
        if (!file.Exists) throw new FileNotFoundException($"'{item.LocalPath}' no longer exists.");
        item.TotalBytes = file.Length;

        if (item.Conflict != ConflictPolicy.Overwrite && await HeadOrNullAsync(item.Bucket, item.Key, ct) is { } existing)
        {
            switch (item.Conflict)
            {
                case ConflictPolicy.Skip:
                    return true;
                case ConflictPolicy.OverwriteIfDifferent when await IsSameAsync(file, existing.ContentLength, existing.ETag, ct):
                    return true;
                case ConflictPolicy.Rename:
                    item.Key = await UniqueKeyAsync(item.Bucket, item.Key, ct);
                    break;
            }
        }

        var contentType = ContentTypes.FromFileName(file.Name);
        var report = ProgressReporter(item);
        if (file.Length <= _options.PartSize)
        {
            await using var stream = new ThrottledStream(file.OpenRead(), _options.Limiter, report);
            await _client.PutObjectAsync(new PutObjectRequest
            {
                BucketName = item.Bucket, Key = item.Key, InputStream = stream, ContentType = contentType, AutoCloseStream = false,
            }, ct);
            return false;
        }

        var upload = await _client.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest
        {
            BucketName = item.Bucket, Key = item.Key, ContentType = contentType,
        }, ct);
        try
        {
            var parts = new List<PartETag>();
            var partNumber = 1;
            for (long offset = 0; offset < file.Length; offset += _options.PartSize, partNumber++)
            {
                var size = Math.Min(_options.PartSize, file.Length - offset);
                var partStart = offset;
                await using var fileStream = file.OpenRead();
                fileStream.Position = offset;
                await using var stream = new ThrottledStream(fileStream, _options.Limiter, p => report(partStart + p), size);
                var part = await _client.UploadPartAsync(new UploadPartRequest
                {
                    BucketName = item.Bucket, Key = item.Key, UploadId = upload.UploadId, PartNumber = partNumber,
                    InputStream = stream, PartSize = size,
                }, ct);
                parts.Add(new PartETag { PartNumber = partNumber, ETag = part.ETag });
            }
            await _client.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest
            {
                BucketName = item.Bucket, Key = item.Key, UploadId = upload.UploadId, PartETags = parts,
            }, ct);
        }
        catch
        {
            await Quietly(() => _client.AbortMultipartUploadAsync(item.Bucket, item.Key, upload.UploadId, CancellationToken.None));
            throw;
        }
        return false;
    }

    private async Task<string> UniqueKeyAsync(string bucket, string key, CancellationToken ct)
    {
        var parent = S3Path.Parent(key);
        var name = S3Path.Name(key);
        var extension = Path.GetExtension(name);
        var stem = name[..^extension.Length];
        for (var i = 1; ; i++)
        {
            var candidate = $"{parent}{stem} ({i}){extension}";
            if (await HeadOrNullAsync(bucket, candidate, ct) is null) return candidate;
        }
    }

    // ---------- downloads ----------

    private async Task<bool> DownloadAsync(TransferItem item, CancellationToken ct)
    {
        using var response = await _client.GetObjectAsync(new GetObjectRequest { BucketName = item.Bucket, Key = item.Key, VersionId = item.VersionId }, ct);
        item.TotalBytes = response.ContentLength;

        if (item.Conflict != ConflictPolicy.Overwrite && File.Exists(item.LocalPath))
        {
            switch (item.Conflict)
            {
                case ConflictPolicy.Skip:
                    return true;
                case ConflictPolicy.OverwriteIfDifferent when await IsSameAsync(new FileInfo(item.LocalPath), response.ContentLength, response.ETag, ct):
                    return true;
                case ConflictPolicy.Rename:
                    var directory = Path.GetDirectoryName(item.LocalPath)!;
                    item.LocalPath = Path.Combine(directory, S3Path.UniqueName(Path.GetFileName(item.LocalPath), n => File.Exists(Path.Combine(directory, n))));
                    break;
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(item.LocalPath)!);
        var partial = item.LocalPath + PartialSuffix;
        try
        {
            await using (var source = new ThrottledStream(response.ResponseStream, _options.Limiter, ProgressReporter(item), response.ContentLength))
            await using (var target = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await source.CopyToAsync(target, ct);
            }
            File.Move(partial, item.LocalPath, overwrite: true);
            if (response.LastModified is { } modified) File.SetLastWriteTimeUtc(item.LocalPath, modified.ToUniversalTime());
        }
        catch
        {
            if (File.Exists(partial)) File.Delete(partial);
            throw;
        }
        return false;
    }

    // ---------- shared ----------

    private Action<long> ProgressReporter(TransferItem item)
    {
        var last = DateTime.MinValue;
        return position =>
        {
            item.TransferredBytes = Math.Min(position, item.TotalBytes);
            var now = DateTime.UtcNow;
            if (now - last < ProgressInterval) return;
            last = now;
            ItemUpdated?.Invoke(item);
        };
    }

    private async Task<GetObjectMetadataResponse?> HeadOrNullAsync(string bucket, string key, CancellationToken ct)
    {
        try
        {
            return await _client.GetObjectMetadataAsync(bucket, key, ct);
        }
        catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <summary>Same size, and same MD5 when the ETag is a plain MD5 (not multipart, not SSE-KMS).</summary>
    internal static async Task<bool> IsSameAsync(FileInfo file, long remoteSize, string? remoteETag, CancellationToken ct)
    {
        if (file.Length != remoteSize) return false;
        var etag = remoteETag?.Trim('"');
        if (etag is null || etag.Contains('-') || etag.Length != 32) return true;
        await using var stream = file.OpenRead();
        var md5 = Convert.ToHexString(await MD5.HashDataAsync(stream, ct));
        return string.Equals(md5, etag, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task Quietly(Func<Task> action)
    {
        try { await action(); }
        catch { /* best effort */ }
    }
}
