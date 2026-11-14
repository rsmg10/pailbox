using Amazon.S3.Util;

namespace S3Explorer.Core.Transfers;

public static class ContentTypes
{
    private const string Fallback = "application/octet-stream";

    private static readonly Dictionary<string, string> Extra = new(StringComparer.OrdinalIgnoreCase)
    {
        [".webp"] = "image/webp", [".avif"] = "image/avif", [".svg"] = "image/svg+xml", [".m3u8"] = "application/vnd.apple.mpegurl",
        [".ts"] = "video/mp2t", [".mp4"] = "video/mp4", [".webm"] = "video/webm", [".json"] = "application/json",
        [".md"] = "text/markdown", [".wasm"] = "application/wasm", [".woff2"] = "font/woff2", [".mjs"] = "text/javascript",
    };

    public static string FromFileName(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        if (extension.Length == 0) return Fallback;
        if (Extra.TryGetValue(extension, out var known)) return known;
        var guessed = AmazonS3Util.MimeTypeFromExtension(extension.ToLowerInvariant());
        return string.IsNullOrEmpty(guessed) ? Fallback : guessed;
    }
}
