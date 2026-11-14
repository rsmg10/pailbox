using System.Text.Json;
using System.Xml.Linq;
using Amazon.S3;
using Amazon.S3.Model;

namespace S3Explorer.Core.Buckets;

public static class BucketPolicyExtensions
{
    /// <summary>
    /// The bucket policy JSON, or null when none is set. Use this instead of GetBucketPolicyAsync:
    /// the SDK hands back a provider's "NoSuchBucketPolicy" error XML as if it were the policy.
    /// </summary>
    public static async Task<string?> GetBucketPolicyOrNullAsync(this IAmazonS3 client, string bucket, CancellationToken ct = default)
    {
        GetBucketPolicyResponse response;
        try
        {
            response = await client.GetBucketPolicyAsync(new GetBucketPolicyRequest { BucketName = bucket }, ct);
        }
        catch (AmazonS3Exception e) when (e.ErrorCode == "NoSuchBucketPolicy")
        {
            return null;
        }

        var policy = response.Policy?.Trim();
        if (string.IsNullOrEmpty(policy)) return null;
        if (!policy.StartsWith('<')) return policy;

        var error = XDocument.Parse(policy).Root;
        var code = error?.Element("Code")?.Value;
        if (code == "NoSuchBucketPolicy") return null;
        throw new AmazonS3Exception(error?.Element("Message")?.Value ?? "Unexpected bucket policy response")
        {
            ErrorCode = code,
            StatusCode = response.HttpStatusCode,
        };
    }

    /// <summary>Catches typos before the server returns an opaque MalformedPolicy error.</summary>
    public static void ValidatePolicyJson(string policy)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(policy);
        }
        catch (JsonException e)
        {
            throw new ArgumentException($"Policy isn't valid JSON: {e.Message}", nameof(policy), e);
        }
        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("Statement", out _))
                throw new ArgumentException("Policy must be a JSON object with a \"Statement\".", nameof(policy));
        }
    }
}
