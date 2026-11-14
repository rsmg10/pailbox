namespace S3Explorer.Core.Connections;

public enum AddressingStyle
{
    /// <summary>https://endpoint/bucket/key — what most S3-compatible providers expect.</summary>
    PathStyle,

    /// <summary>https://bucket.endpoint/key — AWS's default.</summary>
    VirtualHosted,
}

/// <summary>
/// Everything needed to reach an S3-compatible endpoint except the secret key,
/// which lives in the OS keyring and is never written to the profiles file.
/// </summary>
/// <param name="PublicBaseUrl">Optional custom domain / CDN that serves this storage, used when copying public URLs.</param>
public sealed record ConnectionProfile(
    string Name,
    Uri Endpoint,
    string AccessKeyId,
    string Region = "us-east-1",
    AddressingStyle Addressing = AddressingStyle.PathStyle,
    Uri? PublicBaseUrl = null);
