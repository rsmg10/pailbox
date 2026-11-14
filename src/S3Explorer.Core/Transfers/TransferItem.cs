namespace S3Explorer.Core.Transfers;

public enum TransferDirection { Upload, Download }

public enum TransferState { Queued, Running, Completed, Failed, Cancelled, Paused, Skipped }

/// <summary>What to do when the destination already exists.</summary>
public enum ConflictPolicy
{
    Overwrite,
    Skip,

    /// <summary>Write next to it as "name (1).ext".</summary>
    Rename,

    /// <summary>Skip when the destination is identical (same size and MD5 where the ETag allows comparing), otherwise overwrite.</summary>
    OverwriteIfDifferent,
}

public sealed class TransferOptions
{
    public int MaxParallel { get; init; } = 4;

    /// <summary>Files bigger than this upload in parts of this size. S3 requires at least 5 MB per part.</summary>
    public long PartSize { get; init; } = 16 * 1024 * 1024;

    public BandwidthLimiter Limiter { get; init; } = new();
}

public sealed class TransferItem
{
    internal TransferItem(TransferDirection direction, string localPath, string bucket, string key, ConflictPolicy conflict, string? versionId)
    {
        Direction = direction;
        LocalPath = localPath;
        Bucket = bucket;
        Key = key;
        Conflict = conflict;
        VersionId = versionId;
    }

    public Guid Id { get; } = Guid.NewGuid();
    public TransferDirection Direction { get; }
    public string Bucket { get; }
    public ConflictPolicy Conflict { get; }
    public string? VersionId { get; }

    /// <summary>Final local path — differs from the requested one after a download conflict rename.</summary>
    public string LocalPath { get; internal set; }

    /// <summary>Final key — differs from the requested one after an upload conflict rename.</summary>
    public string Key { get; internal set; }

    public TransferState State { get; internal set; } = TransferState.Queued;
    public long TotalBytes { get; internal set; }
    public long TransferredBytes { get; internal set; }
    public string? Error { get; internal set; }
    public DateTimeOffset? StartedAt { get; internal set; }
    public DateTimeOffset? FinishedAt { get; internal set; }

    public double Progress => TotalBytes > 0 ? Math.Clamp((double)TransferredBytes / TotalBytes, 0, 1) : State == TransferState.Completed ? 1 : 0;

    public bool IsFinished => State is TransferState.Completed or TransferState.Failed or TransferState.Cancelled or TransferState.Skipped or TransferState.Paused;

    public string Name => Direction == TransferDirection.Upload ? Path.GetFileName(LocalPath) : Browsing.S3Path.Name(Key);

    internal CancellationTokenSource? Cancellation { get; set; }
    internal bool PauseRequested { get; set; }
}
