using S3Explorer.Core.Connections;

namespace S3Explorer.Core.Sharing;

/// <summary>Copyable references to an object: s3:// URI, direct URL, custom-domain URL, aws-cli command.</summary>
public sealed class LinkBuilder(ConnectionProfile profile)
{
    public static string S3Uri(string bucket, string key) => $"s3://{bucket}/{key}";

    public static string EscapeKey(string key) => string.Join('/', key.Split('/').Select(Uri.EscapeDataString));

    public string ObjectUrl(string bucket, string key)
    {
        var endpoint = profile.Endpoint;
        var authority = endpoint.IsDefaultPort ? endpoint.Host : $"{endpoint.Host}:{endpoint.Port}";
        var basePath = endpoint.AbsolutePath.TrimEnd('/');
        return profile.Addressing == AddressingStyle.VirtualHosted
            ? $"{endpoint.Scheme}://{bucket}.{authority}{basePath}/{EscapeKey(key)}"
            : $"{endpoint.Scheme}://{authority}{basePath}/{bucket}/{EscapeKey(key)}";
    }

    /// <summary>The object's address on the profile's custom domain / CDN, or null if none is set.</summary>
    public string? PublicUrl(string bucket, string key) =>
        profile.PublicBaseUrl is { } baseUrl ? baseUrl.ToString().TrimEnd('/') + "/" + EscapeKey(key) : null;

    public string AwsCliCopyCommand(string bucket, string key)
    {
        var target = profile.Endpoint.Host.EndsWith(".amazonaws.com", StringComparison.OrdinalIgnoreCase)
            ? $"--region {profile.Region}"
            : $"--endpoint-url {profile.Endpoint.GetLeftPart(UriPartial.Authority)}";
        return $"aws s3 cp {ShellQuote(S3Uri(bucket, key))} . {target}";
    }

    private static string ShellQuote(string value) => "'" + value.Replace("'", "'\\''") + "'";
}
