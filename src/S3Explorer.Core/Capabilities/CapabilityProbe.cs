using System.Text;
using Amazon.S3;
using Amazon.S3.Model;
using S3Explorer.Core.Buckets;

namespace S3Explorer.Core.Capabilities;

/// <summary>
/// Finds out what an S3-compatible endpoint actually supports by trying each operation.
/// Object-level checks use throwaway objects under <c>.s3x-probe/&lt;id&gt;/</c>, deleted afterwards.
/// Bucket-level settings (policy, versioning, lifecycle, CORS, ACL) are only read — the probe
/// must be safe to run against a production bucket — so "Supported" there means "readable".
/// </summary>
public sealed class CapabilityProbe(IAmazonS3 client, HttpClient? http = null)
{
    private const string ProbeBody = "s3-explorer capability probe";
    private const string AllUsersUri = "http://acs.amazonaws.com/groups/global/AllUsers";

    private readonly HttpClient _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

    public async Task<CapabilityReport> RunAsync(string bucket, CancellationToken ct = default)
    {
        var prefix = $".s3x-probe/{Guid.NewGuid():N}/";
        var objectKey = prefix + "probe.txt";
        var results = new List<CapabilityResult>();

        async Task<bool> Check(Capability capability, Func<Task<string?>> action)
        {
            var result = await Run(capability, action);
            results.Add(result);
            return result.Status == CapabilityStatus.Supported;
        }

        void Skip(string reason, params Capability[] capabilities) =>
            results.AddRange(capabilities.Select(c => new CapabilityResult(c, CapabilityStatus.Skipped, reason)));

        try
        {
            await Check(Capability.ListBuckets, async () =>
            {
                var response = await client.ListBucketsAsync(ct);
                return $"{response.Buckets?.Count ?? 0} bucket(s) visible";
            });

            var canWrite = await Check(Capability.PutObject, async () =>
            {
                await client.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = objectKey, ContentBody = ProbeBody }, ct);
                return null;
            });

            await Check(Capability.ListObjects, async () =>
            {
                var listing = await client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Prefix = prefix }, ct);
                var keys = (listing.S3Objects ?? []).Select(o => o.Key).ToList();
                if (canWrite && !keys.Contains(objectKey)) throw new IgnoredException("listing did not include the object just written");
                return $"{keys.Count} object(s) under the probe prefix";
            });

            await Check(Capability.MultipartUpload, () => MultipartUpload(bucket, prefix + "multipart.bin", ct));

            if (canWrite)
            {
                await Check(Capability.ServerSideCopy, async () =>
                {
                    await client.CopyObjectAsync(new CopyObjectRequest
                    {
                        SourceBucket = bucket, SourceKey = objectKey, DestinationBucket = bucket, DestinationKey = prefix + "copy.txt",
                    }, ct);
                    await client.GetObjectMetadataAsync(bucket, prefix + "copy.txt", ct);
                    return null;
                });
                await Check(Capability.MetadataReplace, () => MetadataReplace(bucket, objectKey, ct));
                await Check(Capability.ObjectTagging, () => ObjectTagging(bucket, objectKey, ct));
                await Check(Capability.PresignedGet, () => PresignedGet(bucket, objectKey, ct));
                await Check(Capability.ObjectAcl, () => ObjectAcl(bucket, objectKey, ct));
            }
            else
            {
                Skip("needs PutObject", Capability.ServerSideCopy, Capability.MetadataReplace, Capability.ObjectTagging,
                    Capability.PresignedGet, Capability.ObjectAcl);
            }

            await Check(Capability.PresignedPut, () => PresignedPut(bucket, prefix + "presigned.txt", ct));

            await Check(Capability.BucketAcl, async () =>
            {
                var acl = await client.GetBucketAclAsync(new GetBucketAclRequest { BucketName = bucket }, ct);
                return $"read-only check; {acl.Grants?.Count ?? 0} grant(s)";
            });
            await Check(Capability.BucketPolicy, async () =>
            {
                var policy = await client.GetBucketPolicyOrNullAsync(bucket, ct);
                return policy is null ? "read-only check; no policy set" : "read-only check; policy set";
            });
            await Check(Capability.Versioning, async () =>
            {
                var versioning = await client.GetBucketVersioningAsync(new GetBucketVersioningRequest { BucketName = bucket }, ct);
                return $"read-only check; status {versioning.VersioningConfig?.Status?.Value ?? "never enabled"}";
            });
            await Check(Capability.Lifecycle, async () =>
            {
                var lifecycle = await client.GetLifecycleConfigurationAsync(new GetLifecycleConfigurationRequest { BucketName = bucket }, ct);
                return $"read-only check; {lifecycle.Configuration?.Rules?.Count ?? 0} rule(s)";
            });
            await Check(Capability.Cors, async () =>
            {
                var cors = await client.GetCORSConfigurationAsync(new GetCORSConfigurationRequest { BucketName = bucket }, ct);
                return $"read-only check; {cors.Configuration?.Rules?.Count ?? 0} rule(s)";
            });

            await Check(Capability.BatchDelete, () => BatchDelete(bucket, prefix, ct));
        }
        finally
        {
            await CleanUp(bucket, prefix);
        }

        return new CapabilityReport(bucket, DateTimeOffset.UtcNow, results);
    }

    private static async Task<CapabilityResult> Run(Capability capability, Func<Task<string?>> action)
    {
        try
        {
            return new CapabilityResult(capability, CapabilityStatus.Supported, await action());
        }
        catch (IgnoredException ignored)
        {
            return new CapabilityResult(capability, CapabilityStatus.Unsupported, "accepted but ignored: " + ignored.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new CapabilityResult(capability, S3ErrorClassifier.Classify(exception), S3ErrorClassifier.Describe(exception));
        }
    }

    private async Task<string?> MultipartUpload(string bucket, string key, CancellationToken ct)
    {
        var upload = await client.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = key }, ct);
        try
        {
            // A single part may be under the 5 MB minimum because it's also the last part.
            var part = await client.UploadPartAsync(new UploadPartRequest
            {
                BucketName = bucket, Key = key, UploadId = upload.UploadId, PartNumber = 1,
                InputStream = new MemoryStream(Encoding.UTF8.GetBytes(ProbeBody)),
            }, ct);
            await client.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest
            {
                BucketName = bucket, Key = key, UploadId = upload.UploadId,
                PartETags = [new PartETag { PartNumber = 1, ETag = part.ETag }],
            }, ct);
            return null;
        }
        catch
        {
            await Quietly(() => client.AbortMultipartUploadAsync(bucket, key, upload.UploadId, CancellationToken.None));
            throw;
        }
    }

    private async Task<string?> MetadataReplace(string bucket, string key, CancellationToken ct)
    {
        // S3 has no "edit metadata" call: you copy the object onto itself with new metadata.
        var copy = new CopyObjectRequest
        {
            SourceBucket = bucket, SourceKey = key, DestinationBucket = bucket, DestinationKey = key,
            MetadataDirective = S3MetadataDirective.REPLACE, ContentType = "application/x-s3x-probe",
        };
        copy.Metadata.Add("x-amz-meta-s3x-probe", "1");
        await client.CopyObjectAsync(copy, ct);

        var head = await client.GetObjectMetadataAsync(bucket, key, ct);
        if (head.Headers.ContentType != "application/x-s3x-probe" || head.Metadata["x-amz-meta-s3x-probe"] != "1")
            throw new IgnoredException("content type / custom metadata unchanged after copy");
        return null;
    }

    private async Task<string?> ObjectTagging(string bucket, string key, CancellationToken ct)
    {
        await client.PutObjectTaggingAsync(new PutObjectTaggingRequest
        {
            BucketName = bucket, Key = key,
            Tagging = new Tagging { TagSet = [new Tag { Key = "s3x-probe", Value = "1" }] },
        }, ct);
        var tags = await client.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = key }, ct);
        if (!(tags.Tagging ?? []).Any(t => t.Key == "s3x-probe" && t.Value == "1"))
            throw new IgnoredException("tag missing after PutObjectTagging");
        return null;
    }

    private async Task<string?> ObjectAcl(string bucket, string key, CancellationToken ct)
    {
        // public-read on a throwaway probe object is harmless and is the only way to tell a
        // provider that implements ACLs from one that returns 200 and keeps everything private.
        await client.PutObjectAclAsync(new PutObjectAclRequest { BucketName = bucket, Key = key, ACL = S3CannedACL.PublicRead }, ct);
        var acl = await client.GetObjectAclAsync(new GetObjectAclRequest { BucketName = bucket, Key = key }, ct);
        if (!(acl.Grants ?? []).Any(g => g.Grantee?.URI == AllUsersUri))
            throw new IgnoredException("public-read grant not visible after PutObjectAcl");
        await client.PutObjectAclAsync(new PutObjectAclRequest { BucketName = bucket, Key = key, ACL = S3CannedACL.Private }, ct);
        return null;
    }

    private async Task<string?> PresignedGet(string bucket, string key, CancellationToken ct)
    {
        var url = await Presign(bucket, key, HttpVerb.GET);
        using var response = await _http.GetAsync(url, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode) throw new PresignedRequestException(response, body);
        if (body != ProbeBody) throw new IgnoredException("presigned GET returned different content");
        return null;
    }

    private async Task<string?> PresignedPut(string bucket, string key, CancellationToken ct)
    {
        var url = await Presign(bucket, key, HttpVerb.PUT);
        using var response = await _http.PutAsync(url, new StringContent(ProbeBody), ct);
        if (!response.IsSuccessStatusCode) throw new PresignedRequestException(response, await response.Content.ReadAsStringAsync(ct));
        await client.GetObjectMetadataAsync(bucket, key, ct);
        return null;
    }

    private Task<string> Presign(string bucket, string key, HttpVerb verb) =>
        client.GetPreSignedURLAsync(new GetPreSignedUrlRequest
        {
            BucketName = bucket, Key = key, Verb = verb, Expires = DateTime.UtcNow.AddMinutes(5),
            Protocol = client.Config.ServiceURL?.StartsWith("http://", StringComparison.OrdinalIgnoreCase) == true
                ? Protocol.HTTP
                : Protocol.HTTPS,
        });

    private async Task<string?> BatchDelete(string bucket, string prefix, CancellationToken ct)
    {
        var keys = await ListKeys(bucket, prefix);
        if (keys.Count == 0) return "nothing to delete";
        var response = await client.DeleteObjectsAsync(new DeleteObjectsRequest
        {
            BucketName = bucket, Objects = keys.Select(k => new KeyVersion { Key = k }).ToList(),
        }, ct);
        if (response.DeleteErrors is { Count: > 0 } errors)
            throw new InvalidOperationException($"{errors.Count} object(s) not deleted: {errors[0].Code} {errors[0].Message}");
        return $"deleted {keys.Count} object(s) in one request";
    }

    private async Task CleanUp(string bucket, string prefix)
    {
        // Runs even if the probe was cancelled, so it doesn't take the caller's token.
        foreach (var key in await Quietly(() => ListKeys(bucket, prefix)) ?? [])
            await Quietly(() => client.DeleteObjectAsync(bucket, key));

        var uploads = await Quietly(() => client.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = bucket, Prefix = prefix }));
        foreach (var upload in uploads?.MultipartUploads ?? [])
            await Quietly(() => client.AbortMultipartUploadAsync(bucket, upload.Key, upload.UploadId));
    }

    private async Task<List<string>> ListKeys(string bucket, string prefix)
    {
        var listing = await client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Prefix = prefix });
        return (listing.S3Objects ?? []).Select(o => o.Key).ToList();
    }

    private static async Task<T?> Quietly<T>(Func<Task<T>> action) where T : class
    {
        try { return await action(); }
        catch { return null; }
    }

    private sealed class IgnoredException(string message) : Exception(message);

    private sealed class PresignedRequestException(HttpResponseMessage response, string body)
        : Exception($"HTTP {(int)response.StatusCode}: {(body.Length > 200 ? body[..200] : body)}");
}
