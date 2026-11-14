using Amazon.S3;
using Amazon.S3.Model;

namespace S3Explorer.Core.Sharing;

public sealed class Presigner(IAmazonS3 client)
{
    /// <summary>SigV4 presigned URLs can't be valid for longer than 7 days.</summary>
    public static readonly TimeSpan MaxExpiry = TimeSpan.FromDays(7);

    public Task<string> CreateUrlAsync(string bucket, string key, TimeSpan expiresIn, HttpVerb verb = HttpVerb.GET,
        string? downloadFileName = null, string? versionId = null)
    {
        if (expiresIn <= TimeSpan.Zero || expiresIn > MaxExpiry)
            throw new ArgumentOutOfRangeException(nameof(expiresIn), "Presigned URLs must expire within 7 days.");

        var request = new GetPreSignedUrlRequest
        {
            BucketName = bucket, Key = key, Verb = verb, VersionId = versionId,
            Expires = DateTime.UtcNow.Add(expiresIn),
            Protocol = client.Config.ServiceURL?.StartsWith("http://", StringComparison.OrdinalIgnoreCase) == true ? Protocol.HTTP : Protocol.HTTPS,
        };
        if (downloadFileName is { Length: > 0 })
            request.ResponseHeaderOverrides.ContentDisposition = AttachmentDisposition(downloadFileName);
        return client.GetPreSignedURLAsync(request);
    }

    /// <summary>attachment; filename="ascii fallback"; filename*=UTF-8''exact%20name — works for Arabic names too.</summary>
    public static string AttachmentDisposition(string fileName)
    {
        var ascii = new string(fileName.Select(c => c is >= ' ' and < (char)127 and not '"' and not '\\' ? c : '_').ToArray());
        return $"attachment; filename=\"{ascii}\"; filename*=UTF-8''{Uri.EscapeDataString(fileName)}";
    }
}
