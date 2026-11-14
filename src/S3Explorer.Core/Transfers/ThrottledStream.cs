namespace S3Explorer.Core.Transfers;

/// <summary>
/// Read-side wrapper that applies a <see cref="BandwidthLimiter"/> and reports the position reached.
/// Seeking is forwarded, so the SDK can rewind on retries and progress follows it back.
/// </summary>
public sealed class ThrottledStream(Stream inner, BandwidthLimiter limiter, Action<long>? onProgress = null, long? length = null) : Stream
{
    private long _position;

    public override bool CanRead => true;
    public override bool CanSeek => inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => length ?? inner.Length;

    public override long Position
    {
        get => _position;
        set => Seek(value, SeekOrigin.Begin);
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        if (length is { } limit) buffer = buffer[..(int)Math.Min(buffer.Length, Math.Max(0, limit - _position))];
        if (buffer.Length == 0) return 0;
        buffer = buffer[..limiter.ChunkSize(buffer.Length)];
        await limiter.WaitAsync(buffer.Length, ct);
        var read = await inner.ReadAsync(buffer, ct);
        _position += read;
        onProgress?.Invoke(_position);
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
        ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

    public override long Seek(long offset, SeekOrigin origin)
    {
        var start = inner.Position - _position; // where this window begins in the inner stream
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            _ => Length + offset,
        };
        inner.Position = start + target;
        _position = target;
        onProgress?.Invoke(_position);
        return _position;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }
}
