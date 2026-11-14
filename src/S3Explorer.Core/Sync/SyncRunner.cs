using Amazon.S3;
using S3Explorer.Core.Browsing;
using S3Explorer.Core.Operations;
using S3Explorer.Core.Transfers;

namespace S3Explorer.Core.Sync;

public sealed record SyncResult(int Transferred, int Deleted, int Failed, IReadOnlyList<string> Errors);

/// <summary>Applies a <see cref="SyncPlan"/>: transfers go through the queue (so they show up in the UI), deletes are batched.</summary>
public sealed class SyncRunner(IAmazonS3 client, TransferQueue queue)
{
    public async Task<SyncResult> RunAsync(SyncPlan plan, CancellationToken ct = default)
    {
        var request = plan.Request;
        var prefix = S3Path.NormalizeFolder(request.Prefix);
        string LocalPath(string relative) => Path.Combine(request.LocalDirectory, relative.Replace('/', Path.DirectorySeparatorChar));

        var items = plan.Actions.Select(a => a.Kind switch
        {
            SyncActionKind.Upload => queue.EnqueueUpload(LocalPath(a.RelativePath), request.Bucket, prefix + a.RelativePath),
            SyncActionKind.Download => queue.EnqueueDownload(request.Bucket, prefix + a.RelativePath, LocalPath(a.RelativePath)),
            _ => null,
        }).OfType<TransferItem>().ToList();

        var errors = new List<string>();
        var deleted = 0;

        var remoteDeletes = plan.Actions.Where(a => a.Kind == SyncActionKind.DeleteRemote).Select(a => prefix + a.RelativePath).ToList();
        if (remoteDeletes.Count > 0)
        {
            try { deleted += await new ObjectOperations(client).DeleteAsync(request.Bucket, remoteDeletes, ct: ct); }
            catch (Exception e) { errors.Add($"delete remote: {e.Message}"); }
        }
        foreach (var action in plan.Actions.Where(a => a.Kind == SyncActionKind.DeleteLocal))
        {
            try { File.Delete(LocalPath(action.RelativePath)); deleted++; }
            catch (Exception e) { errors.Add($"{action.RelativePath}: {e.Message}"); }
        }

        using (ct.Register(() => items.ForEach(queue.Cancel)))
        {
            while (items.Any(i => !i.IsFinished)) await Task.Delay(50, CancellationToken.None);
        }
        var deleteFailures = errors.Count;
        var unfinished = items.Where(i => i.State is TransferState.Failed or TransferState.Cancelled).ToList();
        errors.AddRange(unfinished.Select(i => $"{i.Key}: {i.Error ?? i.State.ToString()}"));

        return new SyncResult(items.Count(i => i.State == TransferState.Completed), deleted, unfinished.Count + deleteFailures, errors);
    }
}
