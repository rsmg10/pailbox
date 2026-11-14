using System.Diagnostics;
using S3Explorer.Core.Transfers;
using Shouldly;

namespace S3Explorer.Tests.Unit;

public class ThrottledStreamTests
{
    [Fact]
    public async Task Reads_are_limited_to_the_configured_rate()
    {
        var limiter = new BandwidthLimiter { BytesPerSecond = 100_000 };
        await using var stream = new ThrottledStream(new MemoryStream(new byte[300_000]), limiter);

        var watch = Stopwatch.StartNew();
        await stream.CopyToAsync(Stream.Null);

        // 300 KB at 100 KB/s, with the first second's burst allowance: at least ~2s.
        watch.Elapsed.ShouldBeGreaterThan(TimeSpan.FromSeconds(1.8));
    }

    [Fact]
    public async Task Unlimited_does_not_wait()
    {
        await using var stream = new ThrottledStream(new MemoryStream(new byte[5_000_000]), new BandwidthLimiter());

        var watch = Stopwatch.StartNew();
        await stream.CopyToAsync(Stream.Null);

        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void Content_type_is_guessed_from_the_extension()
    {
        ContentTypes.FromFileName("a.png").ShouldBe("image/png");
        ContentTypes.FromFileName("lesson.MP4").ShouldBe("video/mp4");
        ContentTypes.FromFileName("unknown.zzz").ShouldBe("application/octet-stream");
    }
}
