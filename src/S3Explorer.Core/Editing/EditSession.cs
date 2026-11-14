using System.Security.Cryptography;
using Amazon.S3;
using Amazon.S3.Model;

namespace S3Explorer.Core.Editing;

/// <summary>
/// "Edit in external app": downloads an object to a temp folder, watches the file, and uploads it
/// back (debounced) whenever it's saved. Editors that save via a temp file + rename are handled.
/// </summary>
public sealed class EditSession : IDisposable
{
    private readonly IAmazonS3 _client;
    private readonly FileSystemWatcher _watcher;
    private readonly TimeSpan _debounce;
    private readonly string _contentType;
    private readonly SemaphoreSlim _uploadLock = new(1, 1);
    private Timer? _timer;
    private string _lastHash;
    private bool _disposed;

    private EditSession(IAmazonS3 client, string bucket, string key, string localPath, string contentType, string hash, TimeSpan debounce)
    {
        _client = client;
        Bucket = bucket;
        Key = key;
        LocalPath = localPath;
        _contentType = contentType;
        _lastHash = hash;
        _debounce = debounce;

        _watcher = new FileSystemWatcher(Path.GetDirectoryName(localPath)!, Path.GetFileName(localPath))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
        };
        _watcher.Changed += (_, _) => Schedule();
        _watcher.Created += (_, _) => Schedule();
        _watcher.Renamed += (_, _) => Schedule();
        _watcher.EnableRaisingEvents = true;
    }

    public string Bucket { get; }
    public string Key { get; }
    public string LocalPath { get; }
    public DateTimeOffset? LastUploadedAt { get; private set; }

    public event Action? Uploaded;
    public event Action<Exception>? UploadFailed;

    public static async Task<EditSession> StartAsync(IAmazonS3 client, string bucket, string key, string tempRoot, TimeSpan? debounce = null,
        CancellationToken ct = default)
    {
        var directory = Path.Combine(tempRoot, Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(directory);
        var localPath = Path.Combine(directory, Browsing.S3Path.Name(key));

        using var response = await client.GetObjectAsync(bucket, key, ct);
        await using (var file = File.Create(localPath)) await response.ResponseStream.CopyToAsync(file, ct);

        return new EditSession(client, bucket, key, localPath, response.Headers.ContentType ?? Transfers.ContentTypes.FromFileName(localPath),
            await HashAsync(localPath), debounce ?? TimeSpan.FromSeconds(1));
    }

    private void Schedule()
    {
        if (_disposed) return;
        _timer?.Dispose();
        _timer = new Timer(_ => _ = UploadIfChangedAsync(), null, _debounce, Timeout.InfiniteTimeSpan);
    }

    private async Task UploadIfChangedAsync()
    {
        await _uploadLock.WaitAsync();
        try
        {
            if (_disposed || !File.Exists(LocalPath)) return;
            var hash = await HashAsync(LocalPath);
            if (hash == _lastHash) return;

            await _client.PutObjectAsync(new PutObjectRequest { BucketName = Bucket, Key = Key, FilePath = LocalPath, ContentType = _contentType });
            _lastHash = hash;
            LastUploadedAt = DateTimeOffset.UtcNow;
            Uploaded?.Invoke();
        }
        catch (IOException)
        {
            Schedule(); // the editor still has the file open; try again shortly
        }
        catch (Exception e)
        {
            UploadFailed?.Invoke(e);
        }
        finally
        {
            _uploadLock.Release();
        }
    }

    private static async Task<string> HashAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _watcher.Dispose();
        _timer?.Dispose();
        try { Directory.Delete(Path.GetDirectoryName(LocalPath)!, recursive: true); }
        catch (IOException) { /* still open in the editor; it's in the temp folder anyway */ }
    }
}
