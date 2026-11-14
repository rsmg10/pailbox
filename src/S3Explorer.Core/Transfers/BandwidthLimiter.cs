namespace S3Explorer.Core.Transfers;

/// <summary>A token bucket shared by all transfers. <see cref="BytesPerSecond"/> = 0 means unlimited; it can change at any time.</summary>
public sealed class BandwidthLimiter
{
    private readonly object _lock = new();
    private double _available;
    private long _lastRefillTicks = Environment.TickCount64;

    public long BytesPerSecond { get; set; }

    /// <summary>Largest read worth requesting at once, so throttled transfers stay smooth.</summary>
    internal int ChunkSize(int requested) =>
        BytesPerSecond > 0 ? (int)Math.Min(requested, Math.Max(4096, BytesPerSecond / 10)) : requested;

    internal async ValueTask WaitAsync(int bytes, CancellationToken ct)
    {
        while (true)
        {
            TimeSpan wait;
            lock (_lock)
            {
                var rate = BytesPerSecond;
                if (rate <= 0) return;

                var now = Environment.TickCount64;
                _available = Math.Min(rate, _available + (now - _lastRefillTicks) / 1000.0 * rate);
                _lastRefillTicks = now;
                if (_available >= bytes || _available >= rate)
                {
                    _available -= bytes;
                    return;
                }
                wait = TimeSpan.FromSeconds((bytes - _available) / rate);
            }
            await Task.Delay(wait < TimeSpan.FromMilliseconds(5) ? TimeSpan.FromMilliseconds(5) : wait, ct);
        }
    }
}
