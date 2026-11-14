using System.Text.Json;

namespace S3Explorer.Core.Buckets;

/// <summary>Starting points for the policy editor.</summary>
public static class PolicyTemplates
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>Anyone can download objects under <paramref name="prefix"/> (empty = whole bucket).</summary>
    public static string PublicRead(string bucket, string prefix = "") => Serialize(new
    {
        Version = "2012-10-17",
        Statement = new[]
        {
            new
            {
                Sid = "PublicRead",
                Effect = "Allow",
                Principal = new { AWS = new[] { "*" } },
                Action = new[] { "s3:GetObject" },
                Resource = new[] { $"arn:aws:s3:::{bucket}/{prefix}*" },
            },
        },
    });

    /// <summary>Anyone can list the bucket and download objects.</summary>
    public static string PublicListAndRead(string bucket) => Serialize(new
    {
        Version = "2012-10-17",
        Statement = new object[]
        {
            new { Sid = "PublicList", Effect = "Allow", Principal = new { AWS = new[] { "*" } }, Action = new[] { "s3:ListBucket" }, Resource = new[] { $"arn:aws:s3:::{bucket}" } },
            new { Sid = "PublicRead", Effect = "Allow", Principal = new { AWS = new[] { "*" } }, Action = new[] { "s3:GetObject" }, Resource = new[] { $"arn:aws:s3:::{bucket}/*" } },
        },
    });

    /// <summary>Refuses any request that isn't over HTTPS.</summary>
    public static string DenyInsecureTransport(string bucket) => Serialize(new
    {
        Version = "2012-10-17",
        Statement = new[]
        {
            new
            {
                Sid = "DenyInsecureTransport",
                Effect = "Deny",
                Principal = new { AWS = new[] { "*" } },
                Action = new[] { "s3:*" },
                Resource = new[] { $"arn:aws:s3:::{bucket}", $"arn:aws:s3:::{bucket}/*" },
                Condition = new { Bool = new Dictionary<string, string> { ["aws:SecureTransport"] = "false" } },
            },
        },
    });

    private static string Serialize(object policy) => JsonSerializer.Serialize(policy, Indented);
}
